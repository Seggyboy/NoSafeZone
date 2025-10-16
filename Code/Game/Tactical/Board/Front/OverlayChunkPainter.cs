using System;
using System.Collections.Generic;
using Sandbox; // s&box API (Texture, Material). Adjust namespaces if needed.

/// <summary>
/// OverlayChunkPainter
/// --------------------
/// CPU-side painter that builds a per-chunk world-space overlay texture as an RGBA SDF.
/// Channels:
///   R = Road, G = Trail, B = Path, A = Building Pad
/// 
/// Each channel stores a signed distance field (SDF) encoded to UNORM where 0.5 = feature edge,
/// < 0.5 = inside, > 0.5 = outside. The shader decodes and feathers edges via smoothstep.
/// 
/// Coordinate system:
///   - The painter covers a rectangle of world XZ in meters, with resolution `MetersPerTexel`.
///   - `OriginWorldXZ` is the world (x,z) at pixel (0,0). Pixel centers use a +0.5 offset.
///
/// Typical usage:
///   var painter = new OverlayChunkPainter(1024, 1024, 1.0f, new Vector2(0,0), rangeMeters: 4f);
///   painter.AddPolyline(points, halfWidthMeters: 3.5f, OverlayChannel.Road);
///   painter.UploadToMaterial(mat); // sets OverlayA texture + mapping uniforms
/// </summary>
public sealed class OverlayChunkPainter
{
	public readonly int Width;
	public readonly int Height;
	/// <summary>World meters represented by one texel.</summary>
	public readonly float MetersPerTexel;
	/// <summary>World (x,z) coordinate that maps to pixel (0,0).</summary>
	public readonly Vector2 OriginWorldXZ;
	/// <summary>SDF encode/decode range in meters (±RangeMeters maps to 0..1).</summary>
	public readonly float RangeMeters;

	// Distance fields per channel (meters). Initialized to +RangeMeters (far outside).
	private readonly float[] _distR;
	private readonly float[] _distG;
	private readonly float[] _distB;
	private readonly float[] _distA;

	// Cached GPU texture (linear RGBA8, clamp); reused across uploads.
	private Texture _texture;

	public OverlayChunkPainter( int width, int height, float metersPerTexel, Vector2 originWorldXZ, float rangeMeters = 4f )
	{
		if ( width <= 0 || height <= 0 ) throw new ArgumentOutOfRangeException( "Texture size must be positive." );
		if ( metersPerTexel <= 0 ) throw new ArgumentOutOfRangeException( nameof( metersPerTexel ) );

		Width = width;
		Height = height;
		MetersPerTexel = metersPerTexel;
		OriginWorldXZ = originWorldXZ;
		RangeMeters = MathF.Max( 0.01f, rangeMeters );

		int size = Width * Height;
		_distR = new float[size];
		_distG = new float[size];
		_distB = new float[size];
		_distA = new float[size];

		Clear();
	}

	/// <summary>Reset all SDFs to +RangeMeters (meaning nothing is painted yet).</summary>
	public void Clear()
	{
		for ( int i = 0; i < _distR.Length; i++ )
		{
			_distR[i] = RangeMeters;
			_distG[i] = RangeMeters;
			_distB[i] = RangeMeters;
			_distA[i] = RangeMeters;
		}
	}

	/// <summary>World XZ position of pixel center (px,py).</summary>
	public Vector2 PixelToWorld( int px, int py )
	{
		float wx = OriginWorldXZ.x + (px + 0.5f) * MetersPerTexel;
		float wz = OriginWorldXZ.y + (py + 0.5f) * MetersPerTexel;
		return new Vector2( wx, wz );
	}

	/// <summary>Fractional pixel coordinate of a world XZ point (inverse of PixelToWorld for centers).</summary>
	public Vector2 WorldToPixelF( float wx, float wz )
	{
		float px = (wx - OriginWorldXZ.x) / MetersPerTexel - 0.5f;
		float py = (wz - OriginWorldXZ.y) / MetersPerTexel - 0.5f;
		return new Vector2( px, py );
	}

	/// <summary>Paint a polyline (sequence of world XZ points) as a thick capsule chain into a channel.</summary>
	public void AddPolyline( IReadOnlyList<Vector2> ptsWorldXZ, float halfWidthMeters, OverlayChannel ch )
	{
		if ( ptsWorldXZ == null || ptsWorldXZ.Count < 2 ) return;
		for ( int i = 0; i < ptsWorldXZ.Count - 1; i++ )
		{
			AddCapsuleSegment( ptsWorldXZ[i], ptsWorldXZ[i + 1], halfWidthMeters, ch );
		}
	}

	/// <summary>
	/// Upload/refresh the GPU texture and push mapping uniforms to the provided material.
	/// Binds the texture to material param name (default "OverlayA").
	/// </summary>
	public void UploadToMaterial( Material mat, string textureParamName = "OverlayA" )
	{
		

		try
		{
			if ( mat == null )
			{
				Log.Warning( "[Overlay] Material is null — aborting." );
				return;
			}

			var pixels = EncodeToRgbaBytes();
			Log.Info( $"[Overlay] pixels={pixels.Length} size={Width}x{Height}" );

			// Client-only section for texture/bitmap + file write
			

			// Create/update the bound texture
			if ( _texture == null || _texture.Width != Width || _texture.Height != Height )
			{
				_texture = Texture.Create( Width, Height )
					.WithName( textureParamName )
					.WithFormat( ImageFormat.RGBA8888 )
					.Finish();
				Log.Info( "[Overlay] Created _texture" );
			}

			_texture.Update( pixels );
			Log.Info( "[Overlay] Updated _texture" );

			// Optional: save a png so you can inspect it
			FileSystem.Data.CreateDirectory( "roadmaps" );
			using ( var saveTex = Texture.Create( Width, Height ).WithFormat( ImageFormat.RGBA8888 ).Finish() )
			{
				saveTex.Update( pixels );
				var bmp = saveTex.GetBitmap( 0 );
				if ( bmp == null )
				{
					Log.Warning( "[Overlay] GetBitmap returned null; PNG not written." );
				}
				else
				{
					var path = "roadmaps/roadmap.png";
					using var stream = FileSystem.Data.OpenWrite( path );
					stream.Write( bmp.ToPng() );
					Log.Info( $"[Overlay] WROTE ROADMAP PNG: {FileSystem.Data.GetFullPath( path )}" );
				}
			}

			// Bind to material
			mat.Set( textureParamName, _texture );
			mat.Set( "g_flInvMetersPerTexel", 1.0f / MetersPerTexel );
			mat.Set( "g_vOverlayOrigin", OriginWorldXZ );
			mat.Set( "g_OverlayRangeMeters", RangeMeters );

			Log.Info( "[Overlay] DONE UploadToMaterial" );
		}
		catch ( System.Exception ex )
		{
			Log.Error( $"[Overlay] UploadToMaterial EXCEPTION: {ex}" );
		}
	}

	// ---------------------------
	// Core rasterizers
	// ---------------------------

	private void AddCapsuleSegment( in Vector2 a, in Vector2 b, float halfWidth, OverlayChannel ch )
	{
		if ( halfWidth <= 0f ) return;

		// Build a tight AABB in pixel space, inflated by halfWidth + Range for SDF support
		float inflate = halfWidth + RangeMeters; // meters
		Vector2 aPx = WorldToPixelF( a.x, a.y );
		Vector2 bPx = WorldToPixelF( b.x, b.y );

		float minPx = MathF.Min( aPx.x, bPx.x ) - inflate / MetersPerTexel;
		float maxPx = MathF.Max( aPx.x, bPx.x ) + inflate / MetersPerTexel;
		float minPy = MathF.Min( aPx.y, bPx.y ) - inflate / MetersPerTexel;
		float maxPy = MathF.Max( aPx.y, bPx.y ) + inflate / MetersPerTexel;

		int x0 = Math.Clamp( (int)MathF.Floor( minPx ), 0, Width - 1 );
		int x1 = Math.Clamp( (int)MathF.Ceiling( maxPx ), 0, Width - 1 );
		int y0 = Math.Clamp( (int)MathF.Floor( minPy ), 0, Height - 1 );
		int y1 = Math.Clamp( (int)MathF.Ceiling( maxPy ), 0, Height - 1 );

		Vector2 ab = b - a;
		float abLen2 = ab.LengthSquared;
		if ( abLen2 < 1e-8f )
		{
			// Degenerate: treat as a disk at A
			StampCircle( a, halfWidth, ch, x0, x1, y0, y1 );
			return;
		}

		for ( int py = y0; py <= y1; py++ )
		{
			for ( int px = x0; px <= x1; px++ )
			{
				Vector2 p = PixelToWorld( px, py );
				// Closest point on segment AB
				float t = Vector2.Dot( p - a, ab ) / abLen2;
				if ( t < 0f ) t = 0f; else if ( t > 1f ) t = 1f;
				Vector2 c = a + t * ab;

				float dist = (p - c).Length - halfWidth; // signed: negative inside

				int idx = py * Width + px;
				ref float cell = ref ChannelRef( ch, idx );
				if ( dist < cell ) cell = dist; // SDF union via min
			}
		}
	}

	private void StampCircle( Vector2 center, float radius, OverlayChannel ch, int x0, int x1, int y0, int y1 )
	{
		for ( int py = y0; py <= y1; py++ )
		{
			for ( int px = x0; px <= x1; px++ )
			{
				Vector2 p = PixelToWorld( px, py );
				float dist = (p - center).Length - radius; // negative inside
				int idx = py * Width + px;
				ref float cell = ref ChannelRef( ch, idx );
				if ( dist < cell ) cell = dist;
			}
		}
	}

	private ref float ChannelRef( OverlayChannel ch, int idx )
	{
		switch ( ch )
		{
			case OverlayChannel.Road: return ref _distR[idx];
			case OverlayChannel.Trail: return ref _distG[idx];
			case OverlayChannel.Path: return ref _distB[idx];
			case OverlayChannel.Pad: return ref _distA[idx];
			default: return ref _distR[idx];
		}
	}

	// ---------------------------
	// Encoding
	// ---------------------------

	private byte[] EncodeToRgbaBytes()
	{
		var bytes = new byte[Width * Height * 4];
		int o = 0;
		float invRange = 1.0f / RangeMeters;

		for ( int i = 0; i < _distR.Length; i++ )
		{
			float r = EncodeChannel( _distR[i], invRange );
			float g = EncodeChannel( _distG[i], invRange );
			float b = EncodeChannel( _distB[i], invRange );
			float a = EncodeChannel( _distA[i], invRange );

			bytes[o++] = (byte)(r * 255.0f + 0.5f);
			bytes[o++] = (byte)(g * 255.0f + 0.5f);
			bytes[o++] = (byte)(b * 255.0f + 0.5f);
			bytes[o++] = (byte)(a * 255.0f + 0.5f);
		}
		return bytes;

		static float EncodeChannel( float distMeters, float invRangeMeters )
		{
			// Clamp to ±Range before mapping to 0..1 with 0.5 at the boundary
			float d = distMeters * invRangeMeters;
			if ( d < -1f ) d = -1f; else if ( d > 1f ) d = 1f;
			return 0.5f + 0.5f * d;
		}
	}
}

public enum OverlayChannel { Road = 0, Trail = 1, Path = 2, Pad = 3 }

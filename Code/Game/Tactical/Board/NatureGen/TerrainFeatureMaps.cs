using Sandbox;
using System;
using System.Buffers;


public sealed class TerrainFeatureMaps : Component
{
	[Property] public HeightClassMap HeightMap { get; set; }   // your existing generator
	[Property] public int Width { get; set; }
	[Property] public int Length { get; set; }
	[Property] public float TileSize { get; set; } = 1.0f;     // meters per tile
	[Property] public Vector3 SunDir { get; set; } = new( 0.35f, 0.2f, 0.92f ); // normalized-ish; z up
	[Property] public int ActiveZ { get; set; } = 0;

	// Outputs (row-major: x + y*Width)
	public float[] Slope;       // 0..1 approx steepness
	public float[] Aspect;      // 0..1 sun exposure (1 = sun-facing)
	public float[] Drain;       // 0..1 valley/flow proxy (1 = collects water)

	// Internals
	private float[] _height;    // cached height slice for ActiveZ

	protected override void OnValidate()
	{
	
		if ( Width <= 0 || Length <= 0 ) return;
		Alloc();
	}

	public void Initialize(int width, int height)
	{
		Width = width;
		Length = height;
	}

	public void BuildAll()
	{
		if ( HeightMap == null || Width <= 0 || Length <= 0 ) return;

		Alloc();
		FetchHeightSlice();
		ComputeSlope();
		ComputeAspect();
		ComputeDrainageCheap();
		Normalize01( Drain );
	}

	private void Alloc()
	{
		int n = Width * Length;
		Slope ??= new float[n];
		Aspect ??= new float[n];
		Drain ??= new float[n];
		_height ??= new float[n];
	}

	// --- Height access (replace with your actual height fetch) ---
	private void FetchHeightSlice()
	{
		// Assumes HeightMap has a method GetHeight(x,y,z) or similar.
		// If you store quantized "levels", convert to meters here: meters = levels * MetersPerLevel.
		for ( int y = 0; y < Length; y++ )
		{
			for ( int x = 0; x < Width; x++ )
			{
				_height[Idx( x, y )] = HeightMap.GetHeightMeters( x, y ); // <- implement this on your class
			}
		}
	}

	// --- Feature maps ---
	private void ComputeSlope()
	{
		// Central-diff gradient magnitude scaled to ~0..1 based on TileSize
		float inv = 1.0f / MathF.Max( 1e-4f, TileSize );
		for ( int y = 0; y < Length; y++ )
		{
			int y0 = Math.Max( y - 1, 0 );
			int y1 = Math.Min( y + 1, Length - 1 );

			for ( int x = 0; x < Width; x++ )
			{
				int x0 = Math.Max( x - 1, 0 );
				int x1 = Math.Min( x + 1, Width - 1 );

				float hx0 = _height[Idx( x0, y )];
				float hx1 = _height[Idx( x1, y )];
				float hy0 = _height[Idx( x, y0 )];
				float hy1 = _height[Idx( x, y1 )];

				float dhdx = (hx1 - hx0) * 0.5f * inv;
				float dhdy = (hy1 - hy0) * 0.5f * inv;

				// tan(slopeAngle) ≈ |grad|, squish with smoothstep
				float g = MathF.Sqrt( dhdx * dhdx + dhdy * dhdy );
				Slope[Idx( x, y )] = Smooth01( g * 0.8f ); // tune 0.8 to your taste
			}
		}
	}

	private void ComputeAspect()
	{
		// Build normals from gradient, dot with sun dir, map to 0..1
		Vector3 sun = SunDir.Normal;
		for ( int y = 0; y < Length; y++ )
		{
			int y0 = Math.Max( y - 1, 0 );
			int y1 = Math.Min( y + 1, Length - 1 );

			for ( int x = 0; x < Width; x++ )
			{
				int x0 = Math.Max( x - 1, 0 );
				int x1 = Math.Min( x + 1, Width - 1 );

				float hx0 = _height[Idx( x0, y )];
				float hx1 = _height[Idx( x1, y )];
				float hy0 = _height[Idx( x, y0 )];
				float hy1 = _height[Idx( x, y1 )];

				float dhdx = (hx1 - hx0) * 0.5f / MathF.Max( 1e-4f, TileSize );
				float dhdy = (hy1 - hy0) * 0.5f / MathF.Max( 1e-4f, TileSize );

				// Normal from gradient: (-dhdx, -dhdy, 1) then normalize
				Vector3 n = new Vector3( -dhdx, -dhdy, 1f ).Normal;
				float dot = MathF.Max( 0f, Vector3.Dot( n, sun ) ); // 0..1
				Aspect[Idx( x, y )] = dot;
			}
		}
	}

	private void ComputeDrainageCheap()
	{
		int n = Width * Length;
		Array.Clear( Drain, 0, n );

		float[] blur = ArrayPool<float>.Shared.Rent( n );
		try
		{
			// IMPORTANT: BoxBlur must only write the first n elements
			BoxBlur( _height, blur, 1 );

			for ( int i = 0; i < n; i++ )
			{
				float d = blur[i] - _height[i];
				Drain[i] = MathF.Max( 0f, d );
			}
		}
		finally
		{
			ArrayPool<float>.Shared.Return( blur, clearArray: true );
		}

		const int iters = 3;
		for ( int k = 0; k < iters; k++ )
			SingleStepDownhillSpread( Drain, 0.5f );
	}


	private void SingleStepDownhillSpread( float[] field, float push )
	{
		// For each cell, look at 4-neighbors; move some mass to the lowest neighbor
		// (increases concentration in valleys).
		var tmp = new float[field.Length];
		Array.Copy( field, tmp, field.Length );

		for ( int y = 0; y < Length; y++ )
		{
			for ( int x = 0; x < Width; x++ )
			{
				int i = Idx( x, y );
				float bestH = _height[i];
				int bestI = -1;

				// 4-neighborhood (D4)
				TryLower( x + 1, y, ref bestH, ref bestI );
				TryLower( x - 1, y, ref bestH, ref bestI );
				TryLower( x, y + 1, ref bestH, ref bestI );
				TryLower( x, y - 1, ref bestH, ref bestI );

				if ( bestI >= 0 && _height[bestI] < _height[i] )
				{
					float amt = field[i] * push;
					tmp[i] -= amt;
					tmp[bestI] += amt;
				}
			}
		}

		Array.Copy( tmp, field, field.Length );

		void TryLower( int x2, int y2, ref float bestHgt, ref int bestIdx )
		{
			if ( x2 < 0 || x2 >= Width || y2 < 0 || y2 >= Length ) return;
			int j = Idx( x2, y2 );
			float hj = _height[j];
			if ( hj < bestHgt )
			{
				bestHgt = hj;
				bestIdx = j;
			}
		}
	}

	// --- Utilities ---
	private int Idx( int x, int y ) => x + y * Width;

	private static float Smooth01( float x )
	{
		// quick squish; use Mathf.SmoothStep if you prefer
		x = MathX.Clamp( x, 0f, 1f );
		return x * x * (3f - 2f * x);
	}

	private static void Normalize01( float[] a )
	{
		float lo = float.MaxValue, hi = float.MinValue;
		for ( int i = 0; i < a.Length; i++ ) { lo = MathF.Min( lo, a[i] ); hi = MathF.Max( hi, a[i] ); }
		float d = MathF.Max( 1e-6f, hi - lo );
		for ( int i = 0; i < a.Length; i++ ) a[i] = (a[i] - lo) / d;
	}

	private void BoxBlur( float[] src, float[] dst, int r )
	{
		// separable 2-pass box blur, radius r
		Array.Copy( src, dst, src.Length );
		if ( r <= 0 ) return;

		var tmp = new float[src.Length];

		// horizontal
		for ( int y = 0; y < Length; y++ )
		{
			int row = y * Width;
			float sum = 0f;
			int w = Width;
			int span = r * 2 + 1;

			// prime
			for ( int x = -r; x <= r; x++ )
			{
				int xi = Math.Clamp( x, 0, w - 1 );
				sum += dst[row + xi];
			}
			tmp[row + 0] = sum / span;

			for ( int x = 1; x < w; x++ )
			{
				int xa = Math.Clamp( x - r - 1, 0, w - 1 );
				int xb = Math.Clamp( x + r, 0, w - 1 );
				sum += dst[row + xb] - dst[row + xa];
				tmp[row + x] = sum / span;
			}
		}

		// vertical
		for ( int x = 0; x < Width; x++ )
		{
			float sum = 0f;
			int span = r * 2 + 1;

			for ( int y = -r; y <= r; y++ )
			{
				int yi = Math.Clamp( y, 0, Length - 1 );
				sum += tmp[x + yi * Width];
			}
			dst[x + 0 * Width] = sum / span;

			for ( int y = 1; y < Length; y++ )
			{
				int ya = Math.Clamp( y - r - 1, 0, Length - 1 );
				int yb = Math.Clamp( y + r, 0, Length - 1 );
				sum += tmp[x + yb * Width] - tmp[x + ya * Width];
				dst[x + y * Width] = sum / span;
			}
		}
	}
}




/// Debug overlay for TerrainFeatureMaps.
/// Draws a colored tile heatmap as gizmos in the editor (no runtime cost when not visible).
/// Debug overlay for TerrainFeatureMaps (bounded + decimated).



/// Debug overlay for TerrainFeatureMaps (bounded + decimated) using DebugOverlay.
public sealed class TerrainFeatureDebug : Component
{
	[Property] public TerrainFeatureMaps Features { get; set; }
	[Property] public float TileSize { get; set; } = 1.0f;
	[Property] public float ZOffset { get; set; } = 0.05f;
	[Property] public float Alpha { get; set; } = 0.65f;

	// Sampling / decimation
	[Property] public int Step { get; set; } = 1;              // base stride (minimum)
	[Property] public int TargetTiles { get; set; } = 40000;   // cap how many tiles we draw

	// Windowing: pick ONE strategy
	[Property] public bool UseCameraWindow { get; set; } = true;
	[Property] public float ViewRadiusMeters { get; set; } = 200f; // camera-centered XY radius

	[Property] public bool UseExplicitWindow { get; set; } = false;
	[Property] public int WinMinX { get; set; } = 0;
	[Property] public int WinMinY { get; set; } = 0;
	[Property] public int WinMaxX { get; set; } = 0;           // 0 => map max
	[Property] public int WinMaxY { get; set; } = 0;

	[Property] public bool DrawGrid { get; set; } = false;     // outlines for sampled tiles
	[Property] public bool ShowLegend { get; set; } = true;

	public enum Layer { Drain, Slope, Aspect, Height }
	[Property] public Layer Mode { get; set; } = Layer.Drain;

	[Property] public float RemapMin { get; set; } = 0f;
	[Property] public float RemapMax { get; set; } = 1f;

	protected override void OnFixedUpdate()
	{
		// NOTE: still using DrawGizmos hook to run every frame in-editor,
		// but everything below uses DebugOverlay.* instead of Gizmo.Draw.*
		if ( Features == null || Features.Width <= 0 || Features.Length <= 0 ) return;
		if ( Features.Drain == null || Features.Slope == null || Features.Aspect == null ) return;

		int w = Features.Width;
		int h = Features.Length;

		ComputeTileWindow( w, h, out int xs, out int ys, out int xe, out int ye );

		int baseStride = Math.Max( 1, Step );
		int stride = FitStrideForTarget( xs, ys, xe, ye, baseStride, TargetTiles );

		

		// --- per-tile draw (wireframe boxes) ---
		float half = TileSize * 0.5f;

		for ( int y = ys; y <= ye; y += stride )
		{
			int row = y * w;
			for ( int x = xs; x <= xe; x += stride )
			{
				int i = x + row;

				float v = GetValue( i, x, y );
				v = Remap01( v, RemapMin, RemapMax );

				// color (alpha respected by DebugOverlay)
				Color c = Heat( v, Alpha );

				// thin “tile” box at ZOffset (world space)
				Vector3 center = new Vector3( (x + 0.5f) * TileSize, (y + 0.5f) * TileSize, ZOffset );
				Vector3 ext = new Vector3( half * 0.95f, half * 0.95f, 0.001f );

				var bbox = new BBox( center - ext, center + ext );

				// wireframe tile
				DebugOverlay.Box( bbox, c, 0f );

				// optional grid outline (slightly darker)
				if ( DrawGrid )
				{
					Color gc = new Color( 0, 0, 0, 0.15f );
					DrawBBoxOutline( bbox, gc );
				}
			}
		}
	}

	// -------- windowing helpers --------
	private void ComputeTileWindow( int w, int h, out int xs, out int ys, out int xe, out int ye )
	{
		if ( UseExplicitWindow )
		{
			int maxX = w - 1, maxY = h - 1;
			xs = Math.Clamp( WinMinX, 0, maxX );
			ys = Math.Clamp( WinMinY, 0, maxY );
			xe = WinMaxX <= 0 ? maxX : Math.Clamp( WinMaxX, xs, maxX );
			ye = WinMaxY <= 0 ? maxY : Math.Clamp( WinMaxY, ys, maxY );
			return;
		}

		if ( UseCameraWindow && Scene?.Camera is not null )
		{
			Vector3 cam = Scene.Camera.Transform.Position;
			int cx = (int)MathF.Floor( cam.x / TileSize );
			int cy = (int)MathF.Floor( cam.y / TileSize );
			int r = Math.Max( 1, (int)MathF.Ceiling( ViewRadiusMeters / TileSize ) );

			xs = Math.Clamp( cx - r, 0, w - 1 );
			ys = Math.Clamp( cy - r, 0, h - 1 );
			xe = Math.Clamp( cx + r, 0, w - 1 );
			ye = Math.Clamp( cy + r, 0, h - 1 );
			return;
		}

		xs = 0; ys = 0; xe = w - 1; ye = h - 1;
	}

	private static long CountSamples( int xs, int ys, int xe, int ye, int s )
	{
		long nx = (xe - xs) / s + 1;
		long ny = (ye - ys) / s + 1;
		return Math.Max( 0, nx ) * Math.Max( 0, ny );
	}

	private static int FitStrideForTarget( int xs, int ys, int xe, int ye, int baseStride, int targetTiles )
	{
		int s = Math.Max( 1, baseStride );
		if ( targetTiles <= 0 ) return s;

		long tiles = CountSamples( xs, ys, xe, ye, s );
		while ( tiles > targetTiles && s < 1 << 12 )
		{
			s <<= 1;
			tiles = CountSamples( xs, ys, xe, ye, s );
		}
		return s;
	}

	// -------- drawing helpers --------
	private void DrawBBoxOutline( BBox b, Color c )
	{
		// 12 edges
		Vector3[] p =
		{
			new(b.Mins.x, b.Mins.y, b.Mins.z), new(b.Maxs.x, b.Mins.y, b.Mins.z),
			new(b.Maxs.x, b.Maxs.y, b.Mins.z), new(b.Mins.x, b.Maxs.y, b.Mins.z),

			new(b.Mins.x, b.Mins.y, b.Maxs.z), new(b.Maxs.x, b.Mins.y, b.Maxs.z),
			new(b.Maxs.x, b.Maxs.y, b.Maxs.z), new(b.Mins.x, b.Maxs.y, b.Maxs.z)
		};

		// bottom rectangle
		DebugOverlay.Line( new Line(p[0], p[1]), color: c, duration: 0f );
		DebugOverlay.Line( new Line(p[1], p[2]), c, 0f );
		DebugOverlay.Line( new Line (p[2], p[3]), c, 0f );
		DebugOverlay.Line( new Line(p[3], p[0]), c, 0f );

		// top rectangle
		DebugOverlay.Line(new Line( p[4], p[5]), c, 0f );
		DebugOverlay.Line( new Line(p[5], p[6]), c, 0f );
		DebugOverlay.Line( new Line(p[6], p[7]), c, 0f );
		DebugOverlay.Line( new Line(p[7], p[4]), c, 0f );

		// verticals
		DebugOverlay.Line( new Line(p[0], p[4]), c, 0f );
		DebugOverlay.Line( new Line(p[1], p[5]), c, 0f );
		DebugOverlay.Line( new Line(p[2], p[6]), c, 0f );
		DebugOverlay.Line( new Line(p[3], p[7]), c, 0f );
	}

	// -------- value + color --------
	private float GetValue( int i, int x, int y )
	{
		switch ( Mode )
		{
			case Layer.Drain: return Clamp01( Features.Drain[i] );
			case Layer.Slope: return Clamp01( Features.Slope[i] );
			case Layer.Aspect: return Clamp01( Features.Aspect[i] );
			case Layer.Height:
			default:
				float hm = Features.HeightMap?.GetHeightMeters( x, y ) ?? 0f;
				return NormalizeHeightLocal( hm );
		}
	}

	private float _hMin = float.PositiveInfinity, _hMax = float.NegativeInfinity;
	private float NormalizeHeightLocal( float h )
	{
		if ( h < _hMin ) _hMin = h;
		if ( h > _hMax ) _hMax = h;
		float d = MathF.Max( 1e-6f, _hMax - _hMin );
		return (h - _hMin) / d;
	}

	private static float Clamp01( float x ) => Math.Clamp( x, 0f, 1f );

	private static float Remap01( float x, float a, float b )
	{
		if ( b <= a ) return x >= b ? 1f : 0f;
		return Clamp01( (x - a) / (b - a) );
	}

	private static Color Heat( float t, float alpha )
	{
		t = Clamp01( t );
		float hue = (1f - t) * 0.66f; // blue->red
		var rgb = HsvToColor( hue, 1f, 1f, 1f );
		return rgb.WithAlpha( alpha );
	}

	private static Color HsvToColor( float h, float s, float v, float a = 1f )
	{
		h = (h % 1f + 1f) % 1f; s = Math.Clamp( s, 0f, 1f ); v = Math.Clamp( v, 0f, 1f );
		float c = v * s, x = c * (1 - MathF.Abs( (h * 6f % 2f) - 1f )), m = v - c;
		float r, g, b;
		if ( h < 1f / 6f ) { r = c; g = x; b = 0; }
		else if ( h < 2f / 6f ) { r = x; g = c; b = 0; }
		else if ( h < 3f / 6f ) { r = 0; g = c; b = x; }
		else if ( h < 4f / 6f ) { r = 0; g = x; b = c; }
		else if ( h < 5f / 6f ) { r = x; g = 0; b = c; }
		else { r = c; g = 0; b = x; }
		return new Color( r + m, g + m, b + m, a );
	}
}



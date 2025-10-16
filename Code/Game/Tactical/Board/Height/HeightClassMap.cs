using Sandbox;
using System;
using System.Collections.Generic;

/// <summary>
/// Discrete-elevation terrain layer (Option B).
/// - Renders are unchanged (flat tiles); this is a data layer for gameplay & props.
/// - Height is stored as quantized classes [0..Levels-1].
/// - Slope is derived from neighbor diffs (0..255).
/// - Edges (ramps/cliffs) are extracted for prop placement & traversal rules.
/// </summary>
public sealed class HeightClassMap : Component
{
	// ---------- Config ----------

	
	[Property] public int Width { get; set; }
	[Property] public int Length { get; set; }
	[Property] public int ChunkSize { get; set; } = 64;

	[Property] public int Seed { get; set; } = 12345;
	[Property] public byte Levels { get; set; } = 6;          // 0..Levels-1 (e.g., 6)
	[Property] public float MetersPerLevel { get; set; } = 2.5f;

	// Noise shaping
	[Property] public float WorldScale { get; set; } = 4.0f;  // tiles per noise unit (lower = more features)
	[Property] public float HeightPower { get; set; } = 1.2f; // >1 flattens lows / creates plateaus
	[Property] public float DomainWarpAmp { get; set; } = 2.25f;
	[Property] public float DetailFrequency { get; set; } = 2.0f; // detail octave frequency multiplier

	// Slope mapping
	[Property] public float SlopeRef { get; set; } = 1.5f;    // larger = gentler overall slope mapping to 255

	// ---------- Core Arrays ----------
	// 0..Levels-1
	public byte[] HeightClass;     // per-tile height class
	public byte[] Slope255;        // 0..255 derived from discrete gradient
	public float[] VisualHeightMeters;

	// Optional bit flags per cell (N,E,S,W): 2 bits per edge if you want; kept as list instead (below)
	// public byte[] EdgeMask;

	// Extracted edges for prop/render/traversal (chunk-local, pooled)
	public readonly List<EdgeInstance> Edges = new();

	// ---------- Generation Bookkeeping ----------
	private readonly HashSet<(int cx, int cy)> _generated = new();

	// Deterministic value-noise / fBM fields
	private uint _rngA, _rngB;
	private const float INV_255 = 1f / 255f;

	// ---------- Public API ----------

	public void Initialize( int width, int length )
	{
		Width = width;
		Length = length;

		HeightClass = new byte[width * length];
		Slope255 = new byte[width * length];

		_rngA = SplitMix32( (uint)Seed );
		_rngB = SplitMix32( _rngA ^ 0x9E3779B9u );
		VisualHeightMeters = new float[width * length];
		_generated.Clear();
		Edges.Clear();
		InitExtraSeeds();
		OnValidate();
	}

	// --- new bits ---
	public enum TerrainPreset
	{
		Custom = 0,
		DesertPlateau,
		DuneSea,
		RockyCanyon,
		VolcanicBadlands,
		SemiAridSteppe
	}

	[Property] public TerrainPreset Preset { get; set; } = TerrainPreset.Custom;
	[Property] public bool ApplyPresetNow { get; set; } = false;

	private TerrainPreset _lastPreset;

	protected override void OnValidate()
	{
		base.OnValidate();

		// If user ticks ApplyPresetNow or changes dropdown, apply values
		if ( ApplyPresetNow || _lastPreset != Preset )
		{
			ApplyPreset( Preset );
			ApplyPresetNow = false;
			_lastPreset = Preset;
		}
	}

	private void ApplyPreset( TerrainPreset p )
	{
		switch ( p )
		{
			case TerrainPreset.DesertPlateau:
				Levels = 6;
				MetersPerLevel = 12f;
				WorldScale = 18f;
				HeightPower = 1.0f;
				DomainWarpAmp = 1.5f;
				DetailFrequency = 2f;
				SlopeRef = 1.1f;
				break;

			case TerrainPreset.DuneSea:
				Levels = 8;
				MetersPerLevel = 12f;
				WorldScale = 22f;
				HeightPower = 1.3f;
				DomainWarpAmp = 2.2f;
				DetailFrequency = 3f;
				SlopeRef = 1.2f;
				break;

			case TerrainPreset.RockyCanyon:
				Levels = 25;
				MetersPerLevel = 12f;
				WorldScale = 14f;
				HeightPower = 1.4f;
				DomainWarpAmp = 1.0f;
				DetailFrequency = 1f;
				SlopeRef = 1.4f;
				break;

			case TerrainPreset.VolcanicBadlands:
				Levels = 30;
				MetersPerLevel = 12f;
				WorldScale = 12f;
				HeightPower = 1.6f;
				DomainWarpAmp = 3.0f;
				DetailFrequency = 2f;
				SlopeRef = 1.3f;
				break;

			case TerrainPreset.SemiAridSteppe:
				Levels = 12;
				MetersPerLevel = 12f;
				WorldScale = 20f;
				HeightPower = 0.9f;
				DomainWarpAmp = 0.8f;
				DetailFrequency = 1f;
				SlopeRef = 1.0f;
				break;

			case TerrainPreset.Custom:
			default:
				// leave user values as-is
				break;
		}
	}

	/// <summary>Ensure a chunk is generated (height, slope, edges).</summary>
	public void EnsureChunk( int cx, int cy )
	{
		if ( cx < 0 || cy < 0 ) return;
		if ( cx * ChunkSize >= Width || cy * ChunkSize >= Length ) return;
		if ( _generated.Contains( (cx, cy) ) ) return;

		_generated.Add( (cx, cy) );

		GenerateHeights( cx, cy );
		BakeSlopeAndEdges( cx, cy );
	}
	// ---------- New shaping knobs ----------
	[Property] public float ContinentScale { get; set; } = 64f;  // tiles per big feature (bigger = larger landmasses)
	[Property] public float MountainWeight { get; set; } = 0.65f; // 0=dunes, 1=mountains
	[Property] public float RidgeSharpness { get; set; } = 1.10f; // >1 narrows mountain ridges
	[Property] public int TerraceSteps { get; set; } = 0;     // 0=off, else number of terraces before classing
	[Property] public int PostBlurPasses { get; set; } = 0;     // 0..3: optional light blur after quantize

	// ---------- Extra seeds ----------
	private uint _seedCont, _seedWarp1, _seedWarp2, _seedMtn, _seedDune;

	// Call this in Initialize() after you set _rngA/_rngB
	private void InitExtraSeeds()
	{
		_seedCont = SplitMix32( _rngA + 0xC0FFEEu );
		_seedWarp1 = SplitMix32( _rngA ^ 0xA5A5A5A5u );
		_seedWarp2 = SplitMix32( _rngB ^ 0x5A5A5A5Au );
		_seedMtn = SplitMix32( _rngA + 0x1337u );
		_seedDune = SplitMix32( _rngB + 0xBEEFu );
	}

	// In Initialize():
	// ...
	
	// ...

	// ---------- Small helpers ----------
	private static float Lerp( float a, float b, float t ) => a + (b - a) * (t < 0f ? 0f : (t > 1f ? 1f : t));
	private static float Saturate( float v ) => v < 0f ? 0f : (v > 1f ? 1f : v);
	private static float SmoothStep( float a, float b, float x )
	{
		if ( x <= a ) return 0f; if ( x >= b ) return 1f;
		float t = (x - a) / (b - a); return t * t * (3f - 2f * t);
	}

	// Billow = soft dunes
	private static float BillowFbm2D( float x, float y, uint seed, int octaves, float gain, float lacunarity )
	{
		float amp = 1f, freq = 1f, sum = 0f, norm = 0f;
		for ( int i = 0; i < octaves; i++ )
		{
			float v = Value2D( x * freq, y * freq, seed + (uint)(i * 1013904223u) ); // [0..1]
			v = MathF.Abs( v * 2f - 1f ); // billow
			sum += v * amp; norm += amp;
			amp *= gain; freq *= lacunarity;
		}
		return norm > 0f ? sum / norm : 0f; // [0..1]
	}

	// Ridged = sharp mountains
	private static float RidgedFbm2D( float x, float y, uint seed, int octaves, float gain, float lacunarity, float sharp )
	{
		float amp = 1f, freq = 1f, sum = 0f, norm = 0f;
		for ( int i = 0; i < octaves; i++ )
		{
			float v = Value2D( x * freq, y * freq, seed + (uint)(i * 2654435761u) ); // [0..1]
			v = 1f - MathF.Abs( v * 2f - 1f ); // ridged
			v = MathF.Pow( v, sharp );
			sum += v * amp; norm += amp;
			amp *= gain; freq *= lacunarity;
		}
		return norm > 0f ? sum / norm : 0f; // [0..1]
	}

	// Add inside HeightClassMap
	public void BakeAll()
	{
		if ( Width <= 0 || Length <= 0 )
		{
			Log.Warning( "HeightClassMap.BakeAll: Invalid size." );
			return;
		}

		// 1) Generate all heights (chunked loop for cache-friendliness)
		int cmaxX = (Width + ChunkSize - 1) / ChunkSize;
		int cmaxY = (Length + ChunkSize - 1) / ChunkSize;

		for ( int cy = 0; cy < cmaxY; cy++ )
			for ( int cx = 0; cx < cmaxX; cx++ )
			{
				GenerateHeights( cx, cy );
			}

		// 2) Derive slopes/edges ONCE over the whole grid
		Edges.Clear();
		for ( int y = 0; y < Length; y++ )
			for ( int x = 0; x < Width; x++ )
			{
				byte hC = HeightClass[Idx( x, y )];
				byte hL = HeightClass[Idx( x - 1, y )];
				byte hR = HeightClass[Idx( x + 1, y )];
				byte hD = HeightClass[Idx( x, y - 1 )];
				byte hU = HeightClass[Idx( x, y + 1 )];

				float dx = (hR - hL) * 0.5f;
				float dy = (hU - hD) * 0.5f;
				float grad = MathF.Sqrt( dx * dx + dy * dy );
				float norm = Clamp01( grad / MathF.Max( 0.0001f, SlopeRef ) );
				Slope255[Idx( x, y )] = (byte)(norm * 255f);

				// Edges at N,E,S,W (same scheme you already use)
				AddEdgeIfDelta( x, y, 0, AbsDiff( hU, hC ) );
				AddEdgeIfDelta( x, y, 1, AbsDiff( hR, hC ) );
				AddEdgeIfDelta( x, y, 2, AbsDiff( hD, hC ) );
				AddEdgeIfDelta( x, y, 3, AbsDiff( hL, hC ) );
			}

		// 3) Mark all chunks as generated (so EnsureChunk becomes a no-op if called later)
		_generated.Clear();
		for ( int cy = 0; cy < cmaxY; cy++ )
			for ( int cx = 0; cx < cmaxX; cx++ )
				_generated.Add( (cx, cy) );
	}


	/// <summary>Get quantized height class at tile (clamped).</summary>
	public byte GetHeightClass( int x, int y )
	{
		if ( x < 0 || y < 0 || x >= Width || y >= Length )
			return 0;
		x = Math.Clamp( x, 0, Width - 1 );
		y = Math.Clamp( y, 0, Length - 1 );
		
		return HeightClass[Idx( x, y )];
	}

	/// <summary>Get height in "meters" (class * MetersPerLevel).</summary>
	public float GetHeightMeters( int x, int y ) => GetHeightClass( x, y ) * MetersPerLevel;

	/// <summary>Get normalized slope [0..1].</summary>
	public float GetSlope01( int x, int y )
	{
		x = Math.Clamp( x, 0, Width - 1 );
		y = Math.Clamp( y, 0, Length - 1 );
		return Slope255[Idx( x, y )] * INV_255;
	}

	/// <summary>
	/// Carve/flatten a rectangle to a target level, then locally smooth the ring and re-bake slope/edges.
	/// Use this for towns/POI pads.
	/// </summary>
	public void CarveRect( int minX, int minY, int maxX, int maxY, byte targetLevel, int ringSmoothPasses = 2, int ringRadius = 2 )
	{
		minX = Math.Clamp( minX, 0, Width - 1 );
		minY = Math.Clamp( minY, 0, Length - 1 );
		maxX = Math.Clamp( maxX, 0, Width - 1 );
		maxY = Math.Clamp( maxY, 0, Length - 1 );
		if ( targetLevel >= Levels ) targetLevel = (byte)(Levels - 1);

		for ( int y = minY; y <= maxY; y++ )
			for ( int x = minX; x <= maxX; x++ )
				HeightClass[Idx( x, y )] = targetLevel;

		// Smooth ring around the carved area to avoid sheer cliffs
		if ( ringRadius > 0 && ringSmoothPasses > 0 )
			SmoothRing( minX, minY, maxX, maxY, ringRadius, ringSmoothPasses );

		// Re-bake slope/edges for an expanded area only (cheap)
		RebakeArea( minX - (ringRadius + 1), minY - (ringRadius + 1),
					maxX + (ringRadius + 1), maxY + (ringRadius + 1) );
	}

	/// <summary>
	/// Carve along a polyline (e.g., road). Height profile can gently ramp between endpoints.
	/// </summary>
	public void CarvePolyline( IReadOnlyList<(int x, int y)> points, byte startLevel, byte endLevel, int halfWidth = 1 )
	{
		if ( points == null || points.Count < 2 ) return;

		for ( int i = 0; i < points.Count - 1; i++ )
		{
			var (x0, y0) = points[i];
			var (x1, y1) = points[i + 1];

			float t0 = (float)i / (points.Count - 1);
			float t1 = (float)(i + 1) / (points.Count - 1);
			byte h0 = LerpByte( startLevel, endLevel, t0 );
			byte h1 = LerpByte( startLevel, endLevel, t1 );

			CarveSegment( x0, y0, x1, y1, h0, h1, halfWidth );
		}

		// Re-bake a generous bounding box
		var bb = BoundsOf( points, halfWidth + 2 );
		RebakeArea( bb.minX, bb.minY, bb.maxX, bb.maxY );
	}

	// ---------- Internal: Generation ----------

	private void GenerateHeights( int cx, int cy )
	{
		int x0 = cx * ChunkSize;
		int y0 = cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Width );
		int y1 = Math.Min( y0 + ChunkSize, Length );

		// Pass 1: build continuous height in [0..1] with big shapes + detail
		for ( int y = y0; y < y1; y++ )
		{
			for ( int x = x0; x < x1; x++ )
			{
				// --- continents / regions (very low frequency) ---
				float cxn = FbmValue2D( x / ContinentScale, y / ContinentScale, _seedCont, 3, 0.5f, 2.0f ); // 0..1

				// Where to prefer mountains vs dunes
				float mtnRegion = SmoothStep( 0.45f, 0.75f, cxn );  // low → dunes, high → mountains

				// --- domain warp coordinates for mid/high frequency detail ---
				float wx = x / WorldScale;
				float wy = y / WorldScale;

				float dwx = FbmValue2D( wx * 0.45f, wy * 0.45f, _seedWarp1, 2, 0.5f, 2.1f ) * DomainWarpAmp;
				float dwy = FbmValue2D( wx * 0.45f + 100f, wy * 0.45f - 100f, _seedWarp2, 2, 0.5f, 2.1f ) * DomainWarpAmp;

				float u = wx + dwx, v = wy + dwy;

				// --- detail fields ---
				float dunes = BillowFbm2D( u * DetailFrequency, v * DetailFrequency, _seedDune, 4, 0.55f, 2.0f );
				float ridges = RidgedFbm2D( u, v, _seedMtn, 5, 0.55f, 2.05f, RidgeSharpness );

				// Blend dune↔mountain influenced by continents and a global weight
				float blend = Saturate( Lerp( MountainWeight, mtnRegion, 0.5f ) ); // use both knobs
				float hCont = Lerp( dunes, ridges, blend );                         // [0..1]

				// Gentle extra micro variation (very small effect)
				float micro = Value2D( u * 3.0f, v * 3.0f, _seedDune ^ 0x6C8E9CF5u );
				hCont = Lerp( hCont, hCont * 0.85f + micro * 0.15f, 0.25f );

				// Global shaping for plateaus/valleys
				float shaped = MathF.Pow( hCont, MathF.Max( 0.0001f, HeightPower ) );

				// Optional terraces BEFORE classing (nice tabletop look)
				if ( TerraceSteps > 1 )
				{
					float t = MathF.Round( shaped * TerraceSteps ) / TerraceSteps;
					shaped = Saturate( t );
				}

				// Quantize to classes
				byte cls = (byte)Math.Clamp( MathF.Floor( shaped * Levels ), 0f, Levels - 1 );

				int idx = Idx( x, y );
				HeightClass[idx] = cls;
				VisualHeightMeters[idx] = cls * MetersPerLevel;
			}
		}

		// Tiny optional blur after quantization: removes single-tile spikes
		if ( PostBlurPasses > 0 )
		{
			Span<byte> scratch = stackalloc byte[ChunkSize * ChunkSize];
			for ( int pass = 0; pass < PostBlurPasses; pass++ )
			{
				int w = x1 - x0, h = y1 - y0;
				int k = 0;
				for ( int y = y0; y < y1; y++ )
					for ( int x = x0; x < x1; x++ )
					{
						int sum = 0, cnt = 0;
						for ( int yy = y - 1; yy <= y + 1; yy++ )
						{
							if ( yy < 0 || yy >= Length ) continue;
							for ( int xx = x - 1; xx <= x + 1; xx++ )
							{
								if ( xx < 0 || xx >= Width ) continue;
								sum += HeightClass[Idx( xx, yy )];
								cnt++;
							}
						}
						scratch[k++] = (byte)(sum / Math.Max( 1, cnt ));
					}

				// write back
				k = 0;
				for ( int y = y0; y < y1; y++ )
					for ( int x = x0; x < x1; x++ )
						HeightClass[Idx( x, y )] = scratch[k++];
			}
		}
	}


	private void BakeSlopeAndEdges( int cx, int cy )
	{
		int x0 = Math.Max( 0, cx * ChunkSize - 1 );
		int y0 = Math.Max( 0, cy * ChunkSize - 1 );
		int x1 = Math.Min( Width, (cx + 1) * ChunkSize + 1 );
		int y1 = Math.Min( Length, (cy + 1) * ChunkSize + 1 );

		// Remove any existing edges overlapping this region
		RemoveEdgesInRect( x0, y0, x1 - 1, y1 - 1 );

		for ( int y = y0; y < y1; y++ )
		{
			for ( int x = x0; x < x1; x++ )
			{
				byte hC = HeightClass[Idx( x, y )];
				byte hL = HeightClass[Idx( x - 1, y )];
				byte hR = HeightClass[Idx( x + 1, y )];
				byte hD = HeightClass[Idx( x, y - 1 )];
				byte hU = HeightClass[Idx( x, y + 1 )];

				// Discrete gradient magnitude
				float dx = (hR - hL) * 0.5f;
				float dy = (hU - hD) * 0.5f;
				float grad = MathF.Sqrt( dx * dx + dy * dy );

				float norm = Clamp01( grad / MathF.Max( 0.0001f, SlopeRef ) );
				Slope255[Idx( x, y )] = (byte)(norm * 255f);

				// Edges at N,E,S,W
				AddEdgeIfDelta( x, y, 0, AbsDiff( hU, hC ) ); // N
				AddEdgeIfDelta( x, y, 1, AbsDiff( hR, hC ) ); // E
				AddEdgeIfDelta( x, y, 2, AbsDiff( hD, hC ) ); // S
				AddEdgeIfDelta( x, y, 3, AbsDiff( hL, hC ) ); // W
			}
		}
	}

	private void RebakeArea( int minX, int minY, int maxX, int maxY )
	{
		minX = Math.Clamp( minX, 0, Width - 1 );
		minY = Math.Clamp( minY, 0, Length - 1 );
		maxX = Math.Clamp( maxX, 0, Width - 1 );
		maxY = Math.Clamp( maxY, 0, Length - 1 );

		RemoveEdgesInRect( minX, minY, maxX, maxY );

		for ( int y = minY; y <= maxY; y++ )
		{
			for ( int x = minX; x <= maxX; x++ )
			{
				byte hC = HeightClass[Idx( x, y )];
				byte hL = HeightClass[Idx( x - 1, y )];
				byte hR = HeightClass[Idx( x + 1, y )];
				byte hD = HeightClass[Idx( x, y - 1 )];
				byte hU = HeightClass[Idx( x, y + 1 )];

				float dx = (hR - hL) * 0.5f;
				float dy = (hU - hD) * 0.5f;
				float grad = MathF.Sqrt( dx * dx + dy * dy );
				float norm = Clamp01( grad / MathF.Max( 0.0001f, SlopeRef ) );
				Slope255[Idx( x, y )] = (byte)(norm * 255f);

				AddEdgeIfDelta( x, y, 0, AbsDiff( hU, hC ) );
				AddEdgeIfDelta( x, y, 1, AbsDiff( hR, hC ) );
				AddEdgeIfDelta( x, y, 2, AbsDiff( hD, hC ) );
				AddEdgeIfDelta( x, y, 3, AbsDiff( hL, hC ) );
			}
		}
	}

	// ---------- Carving helpers ----------

	private void CarveSegment( int x0, int y0, int x1, int y1, byte h0, byte h1, int halfWidth )
	{
		int dx = Math.Abs( x1 - x0 );
		int dy = Math.Abs( y1 - y0 );
		int sx = x0 < x1 ? 1 : -1;
		int sy = y0 < y1 ? 1 : -1;
		int err = dx - dy;

		int steps = Math.Max( 1, dx + dy );
		int stepIdx = 0;

		while ( true )
		{
			float t = steps <= 1 ? 0f : stepIdx / (float)(steps - 1);
			byte hh = LerpByte( h0, h1, t );

			FillDisk( x0, y0, halfWidth, hh );

			if ( x0 == x1 && y0 == y1 ) break;
			int e2 = 2 * err;
			if ( e2 > -dy ) { err -= dy; x0 += sx; }
			if ( e2 < dx ) { err += dx; y0 += sy; }
			stepIdx++;
		}
	}

	private void FillDisk( int cx, int cy, int radius, byte level )
	{
		int r2 = radius * radius;
		for ( int y = cy - radius; y <= cy + radius; y++ )
		{
			if ( y < 0 || y >= Length ) continue;
			for ( int x = cx - radius; x <= cx + radius; x++ )
			{
				if ( x < 0 || x >= Width ) continue;
				int dx = x - cx, dy = y - cy;
				if ( dx * dx + dy * dy > r2 ) continue;
				HeightClass[Idx( x, y )] = level;
			}
		}
	}

	private void SmoothRing( int minX, int minY, int maxX, int maxY, int radius, int passes )
	{
		// Expand the box
		minX = Math.Max( 0, minX - radius );
		minY = Math.Max( 0, minY - radius );
		maxX = Math.Min( Width - 1, maxX + radius );
		maxY = Math.Min( Length - 1, maxY + radius );

		Span<byte> scratch = stackalloc byte[(maxX - minX + 1) * (maxY - minY + 1)];

		for ( int p = 0; p < passes; p++ )
		{
			// Box blur-ish on HeightClass
			int idx = 0;
			for ( int y = minY; y <= maxY; y++ )
			{
				for ( int x = minX; x <= maxX; x++ )
				{
					int sum = 0, cnt = 0;
					for ( int yy = y - 1; yy <= y + 1; yy++ )
					{
						if ( yy < minY || yy > maxY ) continue;
						for ( int xx = x - 1; xx <= x + 1; xx++ )
						{
							if ( xx < minX || xx > maxX ) continue;
							sum += HeightClass[Idx( xx, yy )];
							cnt++;
						}
					}
					scratch[idx++] = (byte)(sum / Math.Max( 1, cnt ));
				}
			}

			// Write back
			idx = 0;
			for ( int y = minY; y <= maxY; y++ )
				for ( int x = minX; x <= maxX; x++ )
					HeightClass[Idx( x, y )] = scratch[idx++];
		}
	}

	private void RemoveEdgesInRect( int minX, int minY, int maxX, int maxY )
	{
		for ( int i = Edges.Count - 1; i >= 0; i-- )
		{
			var e = Edges[i];
			if ( e.X >= minX && e.X <= maxX && e.Y >= minY && e.Y <= maxY )
				Edges.RemoveAt( i );
		}
	}

	private (int minX, int minY, int maxX, int maxY) BoundsOf( IReadOnlyList<(int x, int y)> pts, int pad )
	{
		int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
		foreach ( var (x, y) in pts )
		{
			if ( x < minX ) minX = x;
			if ( y < minY ) minY = y;
			if ( x > maxX ) maxX = x;
			if ( y > maxY ) maxY = y;
		}
		minX = Math.Max( 0, minX - pad );
		minY = Math.Max( 0, minY - pad );
		maxX = Math.Min( Width - 1, maxX + pad );
		maxY = Math.Min( Length - 1, maxY + pad );
		return (minX, minY, maxX, maxY);
	}

	// ---------- Edges ----------

	private void AddEdgeIfDelta( int x, int y, int dir, byte delta )
	{
		if ( delta == 0 ) return;

		var type = (delta == 1) ? EdgeType.Ramp : EdgeType.Cliff;
		Edges.Add( new EdgeInstance
		{
			X = x,
			Y = y,
			Dir = (byte)dir,
			Type = type,
			Delta = delta
		} );
	}

	// ---------- Indexing & Utils ----------

	private int Idx( int x, int y )
	{
		x = Math.Clamp( x, 0, Width - 1 );
		y = Math.Clamp( y, 0, Length - 1 );
		return y * Width + x;
	}

	private static float Clamp01( float v ) => v < 0f ? 0f : (v > 1f ? 1f : v);
	private static byte LerpByte( byte a, byte b, float t )
	{
		t = Clamp01( t );
		return (byte)Math.Clamp( MathF.Floor( a + (b - a) * t + 0.5f ), 0f, 255f );
	}
	private static byte AbsDiff( byte a, byte b ) => (byte)Math.Abs( a - b );

	// ---------- Deterministic Value Noise (no external deps) ----------

	// Hash a 2D coordinate + seed to [0..1]
	private static float Hash01( int x, int y, uint seed )
	{
		uint h = (uint)x * 0x27d4eb2d + (uint)y * 0x165667b1 + seed;
		h ^= h >> 15; h *= 0x2c1b3c6d;
		h ^= h >> 12; h *= 0x297a2d39;
		h ^= h >> 15;
		return (h & 0xFFFFFF) / 16777215f; // 24-bit -> [0..1]
	}

	// Smoothstep
	private static float Smooth( float t ) => t * t * (3f - 2f * t);

	// 2D value noise (bilinear) in continuous space
	private static float Value2D( float x, float y, uint seed )
	{
		int xi = (int)MathF.Floor( x );
		int yi = (int)MathF.Floor( y );
		float tx = x - xi;
		float ty = y - yi;

		float v00 = Hash01( xi + 0, yi + 0, seed );
		float v10 = Hash01( xi + 1, yi + 0, seed );
		float v01 = Hash01( xi + 0, yi + 1, seed );
		float v11 = Hash01( xi + 1, yi + 1, seed );

		tx = Smooth( tx );
		ty = Smooth( ty );

		float a = MathX.Lerp( v00, v10, tx );
		float b = MathX.Lerp( v01, v11, tx );
		return MathX.Lerp( a, b, ty ); // [0..1]
	}

	// Fractal fBM using Value2D
	private static float FbmValue2D( float x, float y, uint seed, int octaves, float gain, float lacunarity )
	{
		float amp = 1f;
		float freq = 1f;
		float sum = 0f;
		float norm = 0f;

		for ( int i = 0; i < octaves; i++ )
		{
			sum += Value2D( x * freq, y * freq, seed + (uint)(i * 1315423911u) ) * amp;
			norm += amp;
			amp *= gain;
			freq *= lacunarity;
		}

		return norm > 0f ? sum / norm : 0f; // [0..1]
	}

	private static uint SplitMix32( uint x )
	{
		uint z = x + 0x9E3779B9u;
		z = (z ^ (z >> 16)) * 0x85EBCA6Bu;
		z = (z ^ (z >> 13)) * 0xC2B2AE35u;
		return z ^ (z >> 16);
	}


	// === Convenience: tile/world -> top Z ===============================

	/// <summary>Base Z for a given layer index.</summary>
	public static float GetLayerBaseZ( int layerZ )
		=> layerZ * GameConstants.Map.LAYERHEIGHT;

	/// <summary>
	/// Top surface Z of the tile (x,y) on the given layer.
	/// Uses this map’s quantized class * MetersPerLevel.
	/// </summary>
	public float GetTileTopZ( int x, int y, int layerZ = 0 )
	{
		if ( x < 0 || y < 0 || x >= Width || y >= Length )
			return GetLayerBaseZ( layerZ ); // ground level
		x = Math.Clamp( x, 0, Width - 1 );
		y = Math.Clamp( y, 0, Length - 1 );
		return GetLayerBaseZ( layerZ ) + GetHeightMeters( x, y ); // class * MetersPerLevel
	}

	/// <summary>
	/// Top Z sampled from world XY (meters). Converts to tile indices with tileSize.
	/// </summary>
	public float GetWorldTopZ( float worldX, float worldY, float tileSize, int layerZ = 0 )
	{
		int tx = Math.Clamp( (int)MathF.Floor( worldX / MathF.Max( 0.0001f, tileSize ) ), 0, Width - 1 );
		int ty = Math.Clamp( (int)MathF.Floor( worldY / MathF.Max( 0.0001f, tileSize ) ), 0, Length - 1 );
		return GetTileTopZ( tx, ty, layerZ );
	}

	/// <summary>Overloads for vector inputs.</summary>
	public float GetWorldTopZ( Vector2 worldXY, float tileSize, int layerZ = 0 )
		=> GetWorldTopZ( worldXY.x, worldXY.y, tileSize, layerZ );
	public float GetWorldTopZ( Vector3 worldPos, float tileSize, int layerZ = 0 )
		=> GetWorldTopZ( worldPos.x, worldPos.y, tileSize, layerZ );
}

// ---------- Supporting structs ----------

public enum EdgeType : byte { None = 0, Ramp = 1, Cliff = 2 }

public struct EdgeInstance
{
	public int X;
	public int Y;
	/// <summary>0=N, 1=E, 2=S, 3=W</summary>
	public byte Dir;
	public EdgeType Type;
	/// <summary>Height delta across the edge (>=1). 1 = ramp, >=2 = cliff.</summary>
	public byte Delta;
}






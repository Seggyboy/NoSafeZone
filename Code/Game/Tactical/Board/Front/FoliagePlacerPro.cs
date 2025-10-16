using Sandbox;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

//
// FoliagePlacerPro
// - Register multiple species (cactus, shrub, grass…)
// - Each species has a DICTIONARY of models (prefab -> weight)
// - Per-species rules: radius, min grow, min drain, max slope, density
// - Consumes TerrainFeatureMaps (Slope/Drain/Aspect)
// - Poisson-disk sampling for natural spacing
//
public sealed class FoliagePlacerPro : Component
{
	[Property] public TerrainFeatureMaps Features { get; set; }
	[Property] public float TileSize { get; set; } = 1.0f;
	[Property] public int ZLayer { get; set; } = 0;

	// Optional global tuning that affects the "growability" proxy
	[Property] public float DrainWeight { get; set; } = 0.7f;
	[Property] public float CoolWeight { get; set; } = 0.3f; // 1 - Aspect
	[Property] public float SlopeSoftCutoff { get; set; } = 0.55f; // soft-knee for slope masking

	// Build & spawn trigger
	[Property] public bool GenerateNow { get; set; }

	// === Species definition ===
	[Serializable]
	public class ModelWeight
	{
		[Property] public GameObject Prefab { get; set; }
		[Property] public float Weight { get; set; } = 1f;
	}

	[Serializable]
	public class FoliageSpecies
	{
		[Property] public string Name { get; set; } = "Species";

		// This acts like a "dictionary" in the inspector: a list of (Prefab, Weight) pairs.
		[Property] public List<ModelWeight> Models { get; set; } = new();

		[Property] public float Radius { get; set; } = 3f;   // Poisson radius (meters)
		[Property] public float Density { get; set; } = 1f;  // 0..1: probability filter after thresholding

		// Placement constraints
		[Property] public float MinGrow { get; set; } = 0.5f; // based on combined map (noise/moisture proxy)
		[Property] public float MinDrain { get; set; } = 0.0f; // prefer arroyos if >0
		[Property] public float MaxSlope { get; set; } = 0.65f;

		[Property] public int SeedOffset { get; set; } = 0; // to vary distribution per species

		// Optional jitter/random rotation/scale
		[Property] public bool RandomYaw { get; set; } = true;
		[Property] public Vector2 ScaleRange { get; set; } = new( 1.0f, 1.0f );
	}

	[Property] public List<FoliageSpecies> Species { get; set; } = new();

	// Internal caches
	private float[] _grow; // combined growability 0..1
	private Dictionary<FoliageSpecies, WeightedPicker<GameObject>> _pickers = new();

	protected override void OnValidate()
	{
		base.OnValidate();
		if ( GenerateNow )
		{
			GenerateNow = false;
			BuildAll();
		}
	}

	public void BuildAll()
	{
		

		int w = Features.Width;
		int h = Features.Length;
		int n = w * h;
		Log.Info( "FoliagePlacerPro: BuildAll" + n + "tiles calculated." + Species.Count + "Species available.");
		// Build combined growability once (cheap hash noise + maps)
		_grow ??= new float[n];
		for ( int i = 0; i < n; i++ )
		{
			float slope = Features.Slope[i];
			float drain = Features.Drain[i];
			float cool = 1f - Features.Aspect[i];

			float baseNoise = HashNoise01( i ); // super-cheap, deterministic per-cell
			float moisture = Sat.Saturate( drain * DrainWeight + cool * CoolWeight );
			float slopeMask = 1f - SmoothStep( 0.0f, SlopeSoftCutoff, slope );

			_grow[i] = Sat.Saturate( baseNoise * moisture * slopeMask );
		}

		// Build weighted pickers per species
		_pickers.Clear();
		foreach ( var sp in Species )
			_pickers[sp] = BuildPicker( sp.Models );

		// Place each species
		foreach ( var sp in Species )
			PlaceSpecies( sp, w, h );
	}

	private void PlaceSpecies( FoliageSpecies sp, int w, int h )
	{
		if ( sp.Models == null || sp.Models.Count == 0 )
			return;
		
		// Poisson-disk points in TILE COORDS (x,y)
		float radiusTiles = MathF.Max( 0.5f, sp.Radius / MathF.Max( 1e-4f, TileSize ) );
		var pts = PoissonDisk2D.Generate( w, h, radiusTiles, seed: 1337 + sp.SeedOffset );

		var picker = _pickers[sp];
		foreach ( var p in pts )
		{
			int x = (int)p.x;
			int y = (int)p.y;
			if ( x < 0 || x >= w || y < 0 || y >= h ) continue;

			int i = x + y * w;

			// Thresholds
			if ( _grow[i] < sp.MinGrow ) continue;
			if ( Features.Drain[i] < sp.MinDrain ) continue;
			if ( Features.Slope[i] > sp.MaxSlope ) continue;

			// Density cull
			if ( sp.Density < 1f && Game.Random.Float() > sp.Density )
				continue;

			var prefab = picker.Pick();
			if ( prefab == null ) continue;

			SpawnOne( prefab, x, y, sp );
		}
	}

	private void SpawnOne( GameObject prefab, int x, int y, FoliageSpecies sp )
	{
		Log.Info( "Spawning FOLIAGE" );
		var go = prefab.Clone();
		var cx = (x + 0.5f) * GameConstants.Map.TILESIZE;
		var cy = (y + 0.5f) * GameConstants.Map.TILESIZE;
		var z = Features.HeightMap.GetTileTopZ( x, y );
		var pos = new Vector3( cx, cy, z );

		go.WorldPosition = pos;

		if ( sp.RandomYaw )
		{
			var ang = Game.Random.Float( 0f, 360f );
			go.WorldRotation = Rotation.FromYaw( ang );
		}

		if ( sp.ScaleRange.x != 1f || sp.ScaleRange.y != 1f )
		{
			float s = Game.Random.Float( sp.ScaleRange.x, sp.ScaleRange.y );
			go.WorldScale = s;
		}
	}

	// --- Helpers ---

	private static WeightedPicker<GameObject> BuildPicker( List<ModelWeight> models )
	{
		var picker = new WeightedPicker<GameObject>();
		foreach ( var mw in models )
		{
			if ( mw?.Prefab == null || mw.Weight <= 0f ) continue;
			picker.Add( mw.Prefab, mw.Weight );
		}
		return picker;
	}

	private static float SmoothStep( float a, float b, float x )
	{
		if ( b <= a ) return x < a ? 0f : 1f;
		x = Sat.Saturate( (x - a) / (b - a) );
		return x * x * (3f - 2f * x);
	}

	private static float HashNoise01( int i )
	{
		// Cheap deterministic hash -> [0,1]
		uint h = (uint)(i * 374761393);
		h ^= h >> 13;
		h *= 1274126177u;
		h ^= h >> 16;
		return (h & 0xFFFFFF) / 16777215f;
	}

	// --- Weighted picker ---

	private class WeightedPicker<T>
	{
		private readonly List<T> _items = new();
		private readonly List<float> _cdf = new();
		private float _sum;

		public void Add( T item, float weight )
		{
			_sum += weight;
			_items.Add( item );
			_cdf.Add( _sum );
		}

		public T Pick()
		{
			if ( _items.Count == 0 ) return default;
			float r = Game.Random.Float( 0f, _sum );
			int lo = 0, hi = _cdf.Count - 1;
			while ( lo < hi )
			{
				int mid = (lo + hi) >> 1;
				if ( r < _cdf[mid] ) hi = mid; else lo = mid + 1;
			}
			return _items[lo];
		}
	}

	// --- Minimal Poisson disk (2D, uniform radius) ---

	private static class PoissonDisk2D
	{
		public static List<Vector2> Generate( int width, int height, float radius, int k = 30, int seed = 1337 )
		{
			var rand = new Random( seed );
			float cell = radius / MathF.Sqrt( 2f );
			int gw = Math.Max( 1, (int)MathF.Ceiling( width / cell ) );
			int gh = Math.Max( 1, (int)MathF.Ceiling( height / cell ) );
			var grid = new int[gw * gh];
			Array.Fill( grid, -1 );

			var samples = new List<Vector2>( 1024 );
			var active = new List<int>( 128 );

			// seed
			var p0 = new Vector2( NextFloat( rand, 0, width ), NextFloat( rand, 0, height ) );
			samples.Add( p0 );
			active.Add( 0 );
			SetGrid( p0, 0 );

			while ( active.Count > 0 )
			{
				int aidx = active[rand.Next( active.Count )];
				var a = samples[aidx];
				bool found = false;

				for ( int i = 0; i < k; i++ )
				{
					float ang = NextFloat( rand, 0f, MathF.Tau );
					float r = radius * (1f + NextFloat( rand, 0f, 1f )); // [r,2r)
					var p = a + new Vector2( MathF.Cos( ang ), MathF.Sin( ang ) ) * r;

					if ( p.x < 0 || p.x >= width || p.y < 0 || p.y >= height ) continue;

					if ( IsFree( p, radius ) )
					{
						int idx = samples.Count;
						samples.Add( p );
						active.Add( idx );
						SetGrid( p, idx );
						found = true;
						break;
					}
				}

				if ( !found )
				{
					int last = active[^1];
					active.RemoveAt( active.Count - 1 );
					if ( aidx < active.Count ) active[aidx] = last;
				}
			}
			return samples;

			bool IsFree( Vector2 p, float rad )
			{
				int gx = (int)(p.x / cell);
				int gy = (int)(p.y / cell);
				for ( int yy = Math.Max( gy - 2, 0 ); yy <= Math.Min( gy + 2, gh - 1 ); yy++ )
					for ( int xx = Math.Max( gx - 2, 0 ); xx <= Math.Min( gx + 2, gw - 1 ); xx++ )
					{
						int id = grid[xx + yy * gw];
						if ( id < 0 ) continue;
						if ( Vector2.DistanceBetween( p, samples[id] ) < rad ) return false;
					}
				return true;
			}

			void SetGrid( Vector2 p, int id )
			{
				int gx = (int)(p.x / cell);
				int gy = (int)(p.y / cell);
				grid[gx + gy * gw] = id;
			}

			static float NextFloat( Random r, float a, float b ) => (float)(a + r.NextDouble() * (b - a));
		}
	}
}


public static class Sat
{
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static float Saturate( float x ) => Math.Clamp( x, 0f, 1f );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static double Saturate( double x ) => Math.Clamp( x, 0d, 1d );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static Vector2 Saturate( Vector2 v ) =>
		Vector2.Clamp( v, Vector2.Zero, new Vector2( 1f, 1f ) );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static Vector3 Saturate( Vector3 v ) =>
		Vector3.Clamp( v, Vector3.Zero, new Vector3( 1f, 1f, 1f ) );
}

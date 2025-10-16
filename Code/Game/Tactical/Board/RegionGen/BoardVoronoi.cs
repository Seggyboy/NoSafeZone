using System;
using System.Buffers;
using System.Collections.Generic;
using Sandbox;
using System.Threading.Tasks;

public sealed class BoardVoronoiBaker : Component
{
	[Property] public Board Board { get; set; }

	[Property] public XenoTileRenderer TileRenderer { get; set; }

	[Property] public MapTypes MapStyle { get; set; } = MapTypes.City;
	// === Voronoi site grid ===
	[Property] public int RegionSize { get; set; } = 45;        // tiles per jitter cell
	[Property] public int NeighborRadius { get; set; } = 2;     // 1..2 recommended; 2 is safer on big worlds

	// === Roads ===
	[Property] public int RoadHalfWidth { get; set; } = 1;      // Manhattan radius (after EDT), 1 => ~3-wide visually

	// === Town selection ===
	[Property] public int MaxTowns { get; set; } = 10;
	[Property] public int MinRegionAreaTiles { get; set; } = 200;     // only regions with at least this many tiles can host towns
	[Property] public float MinTownSpacingTiles { get; set; } = 60f;  // greedy spacing between chosen towns

	// === Spawning ===
	[Property] public bool SpawnTownObjects { get; set; } = true;
	[Property] public Model TownModel { get; set; }              // optional: visual marker for town center

	// === Flags hygiene ===
	[Property] public bool ClearPreviousRoadTownFlags { get; set; } = true;

	



	// Output
	[Property] public List<VoronoiRegion> Regions { get; private set; } = new();

	[Property] public List<VoronoiRegion> ResidentialRegions => Regions.FindAll( r => r.type == RegionTypes.Town );

	private readonly List<GameObject> _spawnedTownGOs = new();

	// ------------------------------------------------------------


	[Button( "Bake: Regions + Roads + Towns" )]
	public async Task BakeAll()
	{
		if ( !EnsureBoard() ) return;

		int W = Board.Width, H = Board.Length;
		int N = W * H;

		// 0) Clear previous flags if requested
		if ( ClearPreviousRoadTownFlags )
		{
			var tiles = Board.Data.Tiles;
			for ( int i = 0; i < tiles.Length; i++ )
			{
				ref var td = ref tiles[i];
				td.SetFlag( TileFlags.Road, false );
				
				td.SetFlag( TileFlags.TownCenter, false );
			}
		}
		DestroySpawnedTowns();

		// pooled arrays
		var owner = ArrayPool<ushort>.Shared.Rent( N );
		var isBorder = ArrayPool<bool>.Shared.Rent( N );
		var dist = ArrayPool<int>.Shared.Rent( N );

		try
		{
			// 1) Seeds
			var seeds = BuildSeeds( W, H, RegionSize, Board.Seed, out int gridW, out int gridH );

			// 2) Label tiles to nearest seed
			LabelTilesLocalBuckets( W, H, RegionSize, Math.Max( 1, NeighborRadius ), seeds, gridW, gridH, owner );

			// 3) Aggregate regions + stamp RegionId
			Regions = AggregateRegionsAndStampIds( W, H, owner );

			// 4) Borders -> EDT -> stamp roads
			ComputeBorders( W, H, owner, isBorder );
			DilateBordersWithEDTAndStampRoads( W, H, isBorder, dist, RoadHalfWidth );

			// 5) Town centers
			var towns = ChooseTownCenters( W, H, Regions, owner, MaxTowns, MinRegionAreaTiles, MinTownSpacingTiles );
			foreach ( var tc in towns )
			{
				int idx = Board.Index( tc.x, tc.y, 0 );
				ref var td = ref Board.Data.RefAtIndex( idx );
				td.SetFlag( TileFlags.TownCenter, true );
				if ( SpawnTownObjects && TownModel != null ) SpawnTownGO( tc.x, tc.y );
			}

			// 6) Build adjacency (needs 'owner')
			var adjacency = BuildAdjacency( W, H, owner );

			// 7) Pick a hub (largest chosen town, else map center)
			(int hubX, int hubY) hub = towns.Count == 0
				? ((int)(W * 0.5f), (int)(H * 0.5f))
				: (towns[0].x, towns[0].y);

			// 8) Distances used by assigner
			foreach ( var r in Regions )
			{
				float dx = r.centroidX - hub.hubX;
				float dy = r.centroidY - hub.hubY;
				r.distToHub = MathF.Sqrt( dx * dx + dy * dy );
				r.distToEdge = DistanceToEdge( W, H, r.centroidX, r.centroidY );
			}

			// 9) Assign types + generate content
			AssignRegionTypes( MapStyle, adjacency );
			GenerateRegions();
			StampRegionTypePerTile();

			Log.Info( $"Voronoi bake complete. Regions={Regions.Count}, Towns={towns.Count}, Style={MapStyle}" );
		}
		finally
		{
			ArrayPool<ushort>.Shared.Return( owner );
			ArrayPool<bool>.Shared.Return( isBorder, clearArray: true );
			ArrayPool<int>.Shared.Return( dist, clearArray: true );


		}

		// inside BakeAll(), after LabelTilesLocalBuckets(...) produced `owner`
		float ts = GameConstants.Map.TILESIZE;
		int csz = GameConstants.Map.CHUNKSIZE;

		// 1) Extract boundary geometry
		var segs = BuildVoronoiBorderSegments( W, H, owner, ts );

		// 2) Make (or cache) the overlay manager
		var overlayMgr = new RoadOverlayManager( csz, ts, texSize: 1024, sdfRangeMeters: 4f );

		// 3) Pick a physical road half-width in meters.
		//    Your Manhattan radius r≈1 looked ~3 tiles wide visually → ~1.5 tiles half-width.
		float halfWidthMeters = (RoadHalfWidth + 0.5f) * ts;

		// 4) Stamp all segments
		overlayMgr.StampRoadSegments( segs, halfWidthMeters );

		// 5) Upload to chunk materials (you need a way to fetch materials by chunk index)
		overlayMgr.UploadAllToMaterials( ( cx, cz ) => TileRenderer?.GetChunkMaterial( cx, cz ) );
	}

	public Material GetChunkMaterial(int x, int y)
	{
		return Material.Load( "shadertest" );
	}

	private void StampRegionTypePerTile()
	{
		foreach ( var r in Regions )
			foreach ( var idx in r.tiles )
			{
				ref var td = ref Board.Data.RefAtIndex( idx );
				td.RegionType = (byte)r.type;
			}
	}

	private void AssignRegionTypes( MapTypes mapType, List<HashSet<int>> adj )
	{
		var rng = new Random( Board.Seed ^ 0x5EEDBEEF );

		// Utility lambdas
		VoronoiRegion NearestToHub() => Regions.MinBy( r => r.distToHub );
		IEnumerable<VoronoiRegion> ByAreaDesc() => Regions.OrderByDescending( r => r.area );
		IEnumerable<VoronoiRegion> OuterRim() => Regions.OrderBy( r => r.distToEdge );

		void Paint( IEnumerable<VoronoiRegion> set, RegionTypes t, int count )
		{
			foreach ( var r in set )
			{
				if ( count <= 0 ) break;
				if ( r.type == RegionTypes.None ) { r.type = t; count--; }
			}
		}

		// Clear any previous types
		foreach ( var r in Regions ) r.type = RegionTypes.None;

		switch ( mapType )
		{
			case MapTypes.City:
				{
					// Downtown/commercial core = nearest few to hub
					Paint( Regions.OrderBy( r => r.distToHub ), RegionTypes.Commercial, count: 3 );

					// Industrial belts prefer large + near edge
					var industrialOrder = Regions
						.OrderByDescending( r => r.area * 0.7f + (Wedge( r.distToEdge ) * 0.3f) ); // bigger + edge bias
					Paint( industrialOrder, RegionTypes.Industrial, count: 3 );

					// Parks/green belts (wilderness) near edges or random pockets
					Paint( OuterRim(), RegionTypes.Wilderness, count: 3 );

					// Everything unassigned → Residential Town
					foreach ( var r in Regions ) if ( r.type == RegionTypes.None ) r.type = RegionTypes.Town;
					break;
				}

			case MapTypes.Town:
				{
					// 1–2 commercial near hub
					Paint( Regions.OrderBy( r => r.distToHub ), RegionTypes.Commercial, count: 2 );

					// 1 industrial adjacent to a commercial if possible
					var core = Regions.Where( r => r.type == RegionTypes.Commercial ).Select( r => r.id ).ToHashSet();
					var inds = new List<VoronoiRegion>();
					foreach ( var c in core )
						foreach ( var n in adj[c] )
							inds.Add( Regions[n] );
					Paint( inds.OrderByDescending( r => r.area ), RegionTypes.Industrial, count: 1 );

					// Remainder mostly residential with a little green
					int greens = Math.Max( 1, Regions.Count / 8 );
					Paint( OuterRim(), RegionTypes.Wilderness, greens );
					foreach ( var r in Regions ) if ( r.type == RegionTypes.None ) r.type = RegionTypes.Town;
					break;
				}

			case MapTypes.Rural:
				{
					// Vast majority wilderness
					foreach ( var r in Regions ) r.type = RegionTypes.Wilderness;

					// Tiny hamlet: 1–2 Town + 1 Commercial
					Paint( ByAreaDesc(), RegionTypes.Town, count: 2 );
					Paint( Regions.OrderBy( r => r.distToHub ), RegionTypes.Commercial, count: 1 );
					break;
				}

			case MapTypes.Installation:
				{
					// Blue cluster (Military) = hub and its neighbors
					var center = NearestToHub();
					center.type = RegionTypes.Military;

					var ring = new List<VoronoiRegion>();
					foreach ( var n in adj[center.id] ) ring.Add( Regions[n] );
					Paint( ring.OrderByDescending( r => r.area ), RegionTypes.Military, count: 2 );

					// Industrial support adjacent to military
					var sup = new List<VoronoiRegion>();
					foreach ( var m in Regions ) if ( m.type == RegionTypes.Military )
							foreach ( var n in adj[m.id] ) sup.Add( Regions[n] );
					Paint( sup.OrderByDescending( r => r.area ), RegionTypes.Industrial, count: 2 );

					// Support town/commercial nearby
					Paint( Regions.OrderBy( r => r.distToHub ).ThenByDescending( r => r.area ), RegionTypes.Town, count: 2 );
					Paint( Regions.Where( r => r.type == RegionTypes.None ).OrderBy( r => r.distToHub ), RegionTypes.Commercial, count: 1 );

					// Rest is wilderness buffer
					foreach ( var r in Regions ) if ( r.type == RegionTypes.None ) r.type = RegionTypes.Wilderness;
					break;
				}
		}
		// Local helper
		float Wedge( float v ) => v;
	}

	public interface IRegionGenerator
	{
		void Generate( Board board, VoronoiRegion r, Random rng );
	}

	private readonly Dictionary<RegionTypes, IRegionGenerator> _generators =
		new()
		{
		{ RegionTypes.Wilderness, new WildernessGen() },
		{ RegionTypes.Town,       new ResidentialGen() },
		{ RegionTypes.Commercial, new CommercialGen() },
		{ RegionTypes.Industrial, new IndustrialGen() },
		{ RegionTypes.RestStop,   new RestStopGen() },
		{ RegionTypes.Military,   new MilitaryGen() },
		};

	private void GenerateRegions()
	{
		var rng = new Random( Board.Seed ^ 0xC0FFEE );
		foreach ( var r in Regions )
		{
			if ( _generators.TryGetValue( r.type, out var gen ) )
				gen.Generate( Board, r, rng );
		}
	}

	// Forests/parks
	private sealed class WildernessGen : IRegionGenerator
	{
		public void Generate( Board board, VoronoiRegion r, Random rng )
		{
			foreach ( var idx in r.tiles )
			{
				ref var td = ref board.Data.RefAtIndex( idx );
				td.SetFlag( TileFlags.Forest, rng.NextSingle() > 0.25f ? true : false );
				td.SetFlag( TileFlags.Road, td.HasFlag( TileFlags.Road ) ); // preserve roads
				

			}
		}
	}

	// Residential “town”
	private sealed class ResidentialGen : IRegionGenerator
	{
		public void Generate( Board board, VoronoiRegion r, Random rng )
		{
			// Example: sprinkle house lots off existing Voronoi-border roads
			foreach ( var idx in r.tiles )
			{
				ref var td = ref board.Data.RefAtIndex( idx );
				if ( !td.HasFlag( TileFlags.Road ) && rng.Next( 14 ) == 0 )
					td.SetFlag( TileFlags.ResidentialLot, true );
			}
		}
	}

	// Commercial main street
	private sealed class CommercialGen : IRegionGenerator
	{
		public void Generate( Board board, VoronoiRegion r, Random rng )
		{
			// Example: make a denser road grid then mark shop parcels
			foreach ( var idx in r.tiles )
			{
				ref var td = ref board.Data.RefAtIndex( idx );
				// simple pattern: every Nth row/col becomes a street
				(int x, int y, int z) = board.CoordsFromIndex( idx );
				if ( x % 6 == 0 || y % 6 == 0 ) td.SetFlag( TileFlags.Road, true );
				else if ( rng.Next( 6 ) == 0 ) td.SetFlag( TileFlags.ShopLot, true );
			}
		}
	}

	private sealed class IndustrialGen : IRegionGenerator
	{
		public void Generate( Board board, VoronoiRegion r, Random rng )
		{
			foreach ( var idx in r.tiles )
			{
				ref var td = ref board.Data.RefAtIndex( idx );
				// wider blocks, fewer parcels
				(int x, int y, int z)  = board.CoordsFromIndex( idx );
				if ( x % 10 == 0 || y % 10 == 0 ) td.SetFlag( TileFlags.Road, true );
				else if ( rng.Next( 12 ) == 0 ) td.SetFlag( TileFlags.WarehouseLot, true );
			}
		}
	}

	private sealed class RestStopGen : IRegionGenerator
	{
		public void Generate( Board board, VoronoiRegion r, Random rng )
		{
			// small POI near a road
			// find a road tile, stamp fuel/store flags nearby
		}
	}

	private sealed class MilitaryGen : IRegionGenerator
	{
		public void Generate( Board board, VoronoiRegion r, Random rng )
		{
			// perimeter + blocks
			foreach ( var idx in r.tiles )
			{
				ref var td = ref board.Data.RefAtIndex( idx );
				td.SetFlag( TileFlags.MilitaryLot, true );
			}
			// You can then spawn fence rings/buildings using r.min/max bounds or a convex hull of r.tiles
		}
	}


	// ------------------------------------------------------------
	// DATA TYPES
	// ------------------------------------------------------------

	public sealed class VoronoiRegion
	{
		public int id;
		public int area;                // tile count
		public int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
		public float centroidX;         // in tile coords
		public float centroidY;

		public BoardVoronoiBaker.RegionTypes type = BoardVoronoiBaker.RegionTypes.None;

		// Convenience for post selection
		public float distToHub;          // distance (tiles) to chosen hub/primary town
		public float distToEdge;         // min distance to map boundary
		public List<int> tiles = new();  // Board indices of tiles in this region
	}

	private struct Seed
	{
		public int x, y, id;
		public int gx, gy; // grid cell coords (debug/info)
	}

	// ------------------------------------------------------------
	// IMPLEMENTATION
	// ------------------------------------------------------------

	private bool EnsureBoard()
	{
		if ( Board == null ) Board = Scene.GetAllComponents<Board>().FirstOrDefault();
		if ( Board == null || Board.Data == null || Board.Width <= 0 || Board.Length <= 0 )
		{
			Log.Warning( "BoardVoronoiBaker: Board not ready." );
			return false;
		}
		return true;
	}

	private List<Seed> BuildSeeds( int W, int H, int regionSize, int seed, out int gridW, out int gridH )
	{
		gridW = (W + regionSize - 1) / regionSize;
		gridH = (H + regionSize - 1) / regionSize;

		var list = new List<Seed>( gridW * gridH );

		for ( int gy = 0; gy < gridH; gy++ )
		{
			for ( int gx = 0; gx < gridW; gx++ )
			{
				int originX = gx * regionSize;
				int originY = gy * regionSize;

				int cellW = Math.Min( regionSize, W - originX );
				int cellH = Math.Min( regionSize, H - originY );
				if ( cellW <= 0 || cellH <= 0 ) continue;

				int hash = unchecked(gx * 73856093 ^ gy * 19349663 ^ seed * 83492791);
				var rng = new Random( hash & 0x7fffffff );

				int sx = originX + rng.Next( cellW );
				int sy = originY + rng.Next( cellH );

				list.Add( new Seed { x = sx, y = sy, id = list.Count, gx = gx, gy = gy } );
			}
		}
		return list;
	}

	private static int Idx( int x, int y, int W ) => y * W + x;

	/// Label each tile by nearest seed using only local buckets (NeighborRadius). Guarantees *some* id.
	private void LabelTilesLocalBuckets( int W, int H, int regionSize, int neighborRadius, List<Seed> seeds, int gridW, int gridH, ushort[] ownerOut )
	{
		const ushort NONE = 0xFFFF;

		// Bucket single seed per cell (we created one seed per cell)
		var bucket = new Seed?[gridW, gridH];
		foreach ( var s in seeds )
			bucket[s.gx, s.gy] = s;

		// init owners
		for ( int i = 0; i < ownerOut.Length; i++ ) ownerOut[i] = NONE;

		for ( int y = 0; y < H; y++ )
		{
			int gy = y / regionSize;
			for ( int x = 0; x < W; x++ )
			{
				int gx = x / regionSize;

				float best = float.PositiveInfinity;
				int bestId = -1;

				int gxl = Math.Max( 0, gx - neighborRadius );
				int gxr = Math.Min( gridW - 1, gx + neighborRadius );
				int gyt = Math.Max( 0, gy - neighborRadius );
				int gyb = Math.Min( gridH - 1, gy + neighborRadius );

				for ( int by = gyt; by <= gyb; by++ )
					for ( int bx = gxl; bx <= gxr; bx++ )
					{
						var s = bucket[bx, by];
						if ( !s.HasValue ) continue;
						float dx = x - s.Value.x, dy = y - s.Value.y;
						float d2 = dx * dx + dy * dy;
						if ( d2 < best || (d2 == best && s.Value.id < bestId) )
						{
							best = d2; bestId = s.Value.id;
						}
					}

				// Fallback: widen one more ring if nothing found
				if ( bestId < 0 )
				{
					int rr = neighborRadius + 1;
					gxl = Math.Max( 0, gx - rr );
					gxr = Math.Min( gridW - 1, gx + rr );
					gyt = Math.Max( 0, gy - rr );
					gyb = Math.Min( gridH - 1, gy + rr );

					for ( int by = gyt; by <= gyb; by++ )
						for ( int bx = gxl; bx <= gxr; bx++ )
						{
							var s = bucket[bx, by];
							if ( !s.HasValue ) continue;
							float dx = x - s.Value.x, dy = y - s.Value.y;
							float d2 = dx * dx + dy * dy;
							if ( d2 < best || (d2 == best && s.Value.id < bestId) )
							{
								best = d2; bestId = s.Value.id;
							}
						}
				}

				ownerOut[Idx( x, y, W )] = (ushort)Math.Max( 0, bestId ); // ensure some id (0 if still -1)
			}
		}
	}

	/// Build region structs and stamp RegionId into Board tiles. Skips NONE.
	private List<VoronoiRegion> AggregateRegionsAndStampIds( int W, int H, ushort[] owner )
	{
		const ushort NONE = 0xFFFF;

		int maxId = -1;
		for ( int i = 0; i < owner.Length; i++ )
		{
			ushort id = owner[i];
			if ( id != NONE && id > maxId ) maxId = id;
		}

		var regions = new List<VoronoiRegion>( Math.Max( 0, maxId + 1 ) );
		for ( int id = 0; id <= maxId; id++ ) regions.Add( new VoronoiRegion { id = id, area = 0 } );

		var sumX = new long[regions.Count];
		var sumY = new long[regions.Count];

		for ( int y = 0; y < H; y++ )
		{
			for ( int x = 0; x < W; x++ )
			{
				ushort id = owner[Idx( x, y, W )];
				if ( id == NONE || id >= regions.Count ) continue;

				var r = regions[id];
				r.area++;
				if ( x < r.minX ) r.minX = x;
				if ( y < r.minY ) r.minY = y;
				if ( x > r.maxX ) r.maxX = x;
				if ( y > r.maxY ) r.maxY = y;
				regions[id] = r;

				sumX[id] += x;
				sumY[id] += y;

				int idx = Board.Index( x, y, 0 );
				ref var td = ref Board.Data.RefAtIndex( idx );
				td.RegionId = id;

				regions[id].tiles.Add( idx ); 
			}
		}

		for ( int i = 0; i < regions.Count; i++ )
		{
			var r = regions[i];
			if ( r.area > 0 )
			{
				r.centroidX = (float)sumX[i] / r.area;
				r.centroidY = (float)sumY[i] / r.area;
			}
			else { r.minX = r.minY = 0; r.maxX = r.maxY = -1; }
			regions[i] = r;
		}
		return regions;
	}

	/// Compute region borders (skipping NONE comparisons).
	private void ComputeBorders( int W, int H, ushort[] owner, bool[] isBorder )
	{
		const ushort NONE = 0xFFFF;

		// clear
		Array.Clear( isBorder, 0, isBorder.Length );

		// Horizontal
		for ( int y = 0; y < H; y++ )
		{
			int row = y * W;
			for ( int x = 0; x < W - 1; x++ )
			{
				ushort a = owner[row + x];
				ushort b = owner[row + x + 1];
				if ( a == NONE || b == NONE ) continue;
				if ( a != b ) { isBorder[row + x] = true; isBorder[row + x + 1] = true; }
			}
		}
		// Vertical
		for ( int y = 0; y < H - 1; y++ )
		{
			int row = y * W;
			int rowN = (y + 1) * W;
			for ( int x = 0; x < W; x++ )
			{
				ushort a = owner[row + x];
				ushort b = owner[rowN + x];
				if ( a == NONE || b == NONE ) continue;
				if ( a != b ) { isBorder[row + x] = true; isBorder[rowN + x] = true; }
			}
		}
	}

	private List<HashSet<int>> BuildAdjacency( int W, int H, ushort[] owner )
	{
		int N = Regions.Count;
		var adj = new List<HashSet<int>>( N );
		for ( int i = 0; i < N; i++ ) adj.Add( new HashSet<int>() );

		// Horizontal neighbors
		for ( int y = 0; y < H; y++ )
		{
			int row = y * W;
			for ( int x = 0; x < W - 1; x++ )
			{
				int a = owner[row + x];
				int b = owner[row + x + 1];
				if ( a != b ) { if ( a >= 0 ) adj[a].Add( b ); if ( b >= 0 ) adj[b].Add( a ); }
			}
		}
		// Vertical neighbors
		for ( int y = 0; y < H - 1; y++ )
		{
			int row = y * W;
			int rowN = (y + 1) * W;
			for ( int x = 0; x < W; x++ )
			{
				int a = owner[row + x];
				int b = owner[rowN + x];
				if ( a != b ) { if ( a >= 0 ) adj[a].Add( b ); if ( b >= 0 ) adj[b].Add( a ); }
			}
		}
		return adj;
	}

	private static float DistanceToEdge( int W, int H, float x, float y )
	{
		float dx = MathF.Min( x, W - 1 - x );
		float dy = MathF.Min( y, H - 1 - y );
		return MathF.Min( dx, dy );
	}
	/// Dilate borders using an O(N) 2-pass Manhattan distance transform, then stamp roads where dist <= r.
	private void DilateBordersWithEDTAndStampRoads( int W, int H, bool[] isBorder, int[] dist, int r )
	{
		// Manhattan EDT (2 passes)
		const int INF = 1_000_000_000;

		// init
		for ( int i = 0; i < dist.Length; i++ ) dist[i] = isBorder[i] ? 0 : INF;

		// pass 1: top-left -> bottom-right
		for ( int y = 0; y < H; y++ )
		{
			int row = y * W;
			for ( int x = 0; x < W; x++ )
			{
				int i = row + x;
				int d = dist[i];
				if ( x > 0 ) d = Math.Min( d, dist[i - 1] + 1 );
				if ( y > 0 ) d = Math.Min( d, dist[i - W] + 1 );
				dist[i] = d;
			}
		}

		// pass 2: bottom-right -> top-left
		for ( int y = H - 1; y >= 0; y-- )
		{
			int row = y * W;
			for ( int x = W - 1; x >= 0; x-- )
			{
				int i = row + x;
				int d = dist[i];
				if ( x < W - 1 ) d = Math.Min( d, dist[i + 1] + 1 );
				if ( y < H - 1 ) d = Math.Min( d, dist[i + W] + 1 );
				dist[i] = d;
			}
		}

		// stamp roads
		if ( r < 0 ) r = 0;
		for ( int i = 0; i < dist.Length; i++ )
		{
			if ( dist[i] <= r )
			{
				ref var td = ref Board.Data.RefAtIndex( i );
				td.SetFlag( TileFlags.Road, true );
			}
		}
	}

	/// Select town centers from region centroids with area & spacing rules. Returns chosen (x,y) in tile coords.
	private List<(int x, int y, int regionId)> ChooseTownCenters( int W, int H, List<VoronoiRegion> regions, ushort[] owner, int maxTowns, int minArea, float minSpacing )
	{
		var candidates = new List<(int regionId, float cx, float cy, int area)>();
		for ( int i = 0; i < regions.Count; i++ )
		{
			var r = regions[i];
			if ( r.area >= minArea && r.maxX >= r.minX && r.maxY >= r.minY )
				candidates.Add( (r.id, r.centroidX, r.centroidY, r.area) );
		}

		// Greedy by area (largest first), enforcing min spacing
		candidates.Sort( ( a, b ) => b.area.CompareTo( a.area ) );

		var chosen = new List<(int x, int y, int regionId)>();
		foreach ( var c in candidates )
		{
			if ( chosen.Count >= maxTowns ) break;

			int cx = (int)MathF.Round( c.cx );
			int cy = (int)MathF.Round( c.cy );
			cx = Math.Clamp( cx, 0, W - 1 );
			cy = Math.Clamp( cy, 0, H - 1 );

			// Nudge centroid into its own region if rounding landed outside (search small radius)
			if ( owner[Idx( cx, cy, W )] != (ushort)c.regionId )
			{
				const int searchR = 8;
				bool found = false;
				for ( int ry = -searchR; ry <= searchR && !found; ry++ )
					for ( int rx = -searchR; rx <= searchR && !found; rx++ )
					{
						int nx = cx + rx, ny = cy + ry;
						if ( (uint)nx >= (uint)W || (uint)ny >= (uint)H ) continue;
						if ( owner[Idx( nx, ny, W )] == (ushort)c.regionId ) { cx = nx; cy = ny; found = true; }
					}
				if ( !found ) continue; // give up on this region if something is odd
			}

			// Spacing check vs. already chosen
			bool tooClose = false;
			foreach ( var t in chosen )
			{
				float dx = cx - t.x, dy = cy - t.y;
				if ( dx * dx + dy * dy < minSpacing * minSpacing ) { tooClose = true; break; }
			}
			if ( tooClose ) continue;

			chosen.Add( (cx, cy, c.regionId) );
		}
		return chosen;
	}

	private void SpawnTownGO( int x, int y )
	{
		float ts = GameConstants.Map.TILESIZE;
		var go = new GameObject( $"Town_{x}_{y}" ) { Parent = GameObject };
		var mr = go.AddComponent<ModelRenderer>();
		mr.Model = TownModel;
		go.WorldPosition = new Vector3( x * ts + ts * 0.5f, y * ts + ts * 0.5f, 0f );
		_spawnedTownGOs.Add( go );
	}

	private void DestroySpawnedTowns()
	{
		for ( int i = _spawnedTownGOs.Count - 1; i >= 0; i-- )
		{
			var go = _spawnedTownGOs[i];
			if ( go != null && go.IsValid ) go.Destroy();
		}
		_spawnedTownGOs.Clear();
	}

	static List<Segment2> BuildVoronoiBorderSegments( int W, int H, ushort[] owner, float tileSize /* GameConstants.Map.TILESIZE */)
	{
		const ushort NONE = 0xFFFF;
		var segs = new List<Segment2>( W * H / 2 );

		// Vertical boundaries (difference across +X): segment is a vertical line at x+1
		for ( int y = 0; y < H; y++ )
		{
			int row = y * W;
			for ( int x = 0; x < W - 1; x++ )
			{
				ushort a = owner[row + x];
				ushort b = owner[row + x + 1];
				if ( a == NONE || b == NONE || a == b ) continue;

				float X = (x + 1) * tileSize;
				float Y0 = y * tileSize;
				float Y1 = (y + 1) * tileSize;
				segs.Add( new Segment2( new Vector2( X, Y0 ), new Vector2( X, Y1 ) ) );
			}
		}

		// Horizontal boundaries (difference across +Y): segment is a horizontal line at y+1
		for ( int y = 0; y < H - 1; y++ )
		{
			int row = y * W;
			int rowN = (y + 1) * W;
			for ( int x = 0; x < W; x++ )
			{
				ushort a = owner[row + x];
				ushort b = owner[rowN + x];
				if ( a == NONE || b == NONE || a == b ) continue;

				float Y = (y + 1) * tileSize;
				float X0 = x * tileSize;
				float X1 = (x + 1) * tileSize;
				segs.Add( new Segment2( new Vector2( X0, Y ), new Vector2( X1, Y ) ) );
			}
		}

		return segs;
	}


	public enum RegionTypes
	{
		None,
		Wilderness,
		Town,
		Commercial,
		Industrial,
		RestStop,
		Military,
		Road
	}

	public enum MapTypes
	{
		Rural,
		Town,
		City,
		Installation
	}



}

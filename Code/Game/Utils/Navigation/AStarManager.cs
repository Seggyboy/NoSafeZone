using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public sealed class AStarManager : Component
{
	[Property] private Board Board;
	[Property] private AStarPathFinder Pathfinder;
	[Property] public OccupancyMap Occupancy { get; set; }

	// Editor tuning
	[Property] public int MaxPathsPerFrame { get; set; } = 12;
	[Property] public int CacheCapacity { get; set; } = 256;
	[Property] public int RangeCacheCapacity { get; set; } = 128;
	[Property] public int AccessibleCacheCapacity { get; set; } = 128;

	public static AStarManager Instance { get; private set; }

	// Queued requests
	private readonly Queue<PathRequest> _queue = new();

	// Path cache (index → index)
	private readonly Dictionary<PathKey, List<int>> _cache = new();
	private readonly LinkedList<PathKey> _lru = new();
	private readonly Dictionary<PathKey, LinkedListNode<PathKey>> _lruNodes = new();

	// Range cache (pure geometry)
	private readonly Dictionary<RangeKey, List<int>> _rangeCache = new();
	private readonly LinkedList<RangeKey> _rangeLru = new();
	private readonly Dictionary<RangeKey, LinkedListNode<RangeKey>> _rangeLruNodes = new();

	// Reachable cache (depends on occupancy)
	private readonly Dictionary<ReachKey, List<int>> _accessibleCache = new();
	private readonly LinkedList<ReachKey> _accessibleLru = new();
	private readonly Dictionary<ReachKey, LinkedListNode<ReachKey>> _accessibleLruNodes = new();

	// Bump when static map changes (walls/doors/etc.)
	public int BoardVersion { get; private set; }

	// Track last occupancy version we saw
	private int _lastOccVersion = -1;

	protected override void OnAwake()
	{
		if ( Instance != null && Instance != this )
			Log.Warning( "AStarManager: replacing existing singleton." );
		Instance = this;
	}

	protected override void OnStart()
	{
		if ( Board == null )
			Board = Scene.GetAllComponents<Board>().FirstOrDefault();

		if ( Pathfinder == null && Board != null )
			Pathfinder = new AStarPathFinder( Board ); // must support index APIs

		if ( Occupancy == null )
			Occupancy = Scene.GetAllComponents<OccupancyMap>().FirstOrDefault();

		if ( Board == null || Pathfinder == null )
		{
			Log.Error( "AStarManager: missing Board or Pathfinder." );
			Enabled = false;
			return;
		}

		_lastOccVersion = Occupancy?.Version ?? -1;
	}

	protected override void OnDisabled()
	{
		if ( Instance == this ) Instance = null;
	}

	/// Invalidate everything when board (static) changes
	public void InvalidateAll()
	{
		_cache.Clear(); _lru.Clear(); _lruNodes.Clear();
		_rangeCache.Clear(); _rangeLru.Clear(); _rangeLruNodes.Clear();
		_accessibleCache.Clear(); _accessibleLru.Clear(); _accessibleLruNodes.Clear();
		BoardVersion++;
	}

	// -------- Public API (sync) --------

	public List<int> RequestIndexPath( int startIdx, int endIdx, bool useReserveSystem )
	{
		if ( !ValidateInputs( startIdx, endIdx ) ) return null;

		int occVer = Occupancy?.Version ?? 0;
		var key = MakeKey( startIdx, endIdx, useReserveSystem, occVer );
		if ( TryGetCached( key, out var cached ) ) return CloneList( cached );

		var path = Pathfinder.FindPathIndices( startIdx, endIdx, useReserveSystem, Occupancy );
		PutCache( key, path );
		return path;
	}

	public List<Vector3> RequestWorldPath( int startIdx, int endIdx, bool useReserveSystem )
	{
		var indices = RequestIndexPath( startIdx, endIdx, useReserveSystem );
		if ( indices == null ) return null;

		float ts = GameConstants.Map.TILESIZE;
		var outList = new List<Vector3>( indices.Count );
		for ( int i = 0; i < indices.Count; i++ )
		{
			Board.FromIndex( indices[i], out int x, out int y, out _ );
			outList.Add( new Vector3( x * ts, y * ts, 0f ) );
		}
		return outList;
	}

	// -------- Public API (budgeted queue) --------

	public void EnqueuePath( int startIdx, int endIdx, bool useReserveSystem, Action<List<int>> onReady )
	{
		if ( !ValidateInputs( startIdx, endIdx ) ) { onReady?.Invoke( null ); return; }

		int occVer = Occupancy?.Version ?? 0;
		var key = MakeKey( startIdx, endIdx, useReserveSystem, occVer );
		if ( TryGetCached( key, out var cached ) ) { onReady?.Invoke( CloneList( cached ) ); return; }

		_queue.Enqueue( new PathRequest( key, startIdx, endIdx, useReserveSystem, onReady ) );
	}

	// -------- Range / Reach (cached) --------

	// Pure geometry (no occupancy)
	public List<int> RequestTilesInRange( int startIdx, int range )
	{
		if ( Pathfinder == null || !Board.IsValidIndex( startIdx ) ) return null;

		var key = new RangeKey( startIdx, range, BoardVersion );
		if ( _rangeCache.TryGetValue( key, out var cached ) )
		{
			TouchRangeLRU( key );
			return CloneList( cached );
		}

		var res = Pathfinder.GetTilesInRangeIndices( startIdx, range );
		PutRangeCache( key, res );
		return res;
	}

	// Depends on occupancy
	public List<int> RequestAvailableTiles( int startIdx, int timeUnits, int costPerTile )
	{
		if ( Pathfinder == null || !Board.IsValidIndex( startIdx ) ) return null;

		int occVer = Occupancy?.Version ?? 0;
		var key = new ReachKey( startIdx, timeUnits, costPerTile, BoardVersion, occVer );
		if ( _accessibleCache.TryGetValue( key, out var cached ) )
		{
			TouchAccessibleLRU( key );
			return CloneList( cached );
		}

		var res = Pathfinder.GetAccessibleTilesIndices( startIdx, timeUnits, costPerTile, Occupancy );
		PutAccessibleCache( key, res );
		return res;
	}

	// Octile distance on indices
	public float RequestDistance( int aIdx, int bIdx )
	{
		if ( !Board.IsValidIndex( aIdx ) || !Board.IsValidIndex( bIdx ) ) return float.MaxValue;
		Board.FromIndex( aIdx, out int ax, out int ay, out _ );
		Board.FromIndex( bIdx, out int bx, out int by, out _ );
		int dx = Math.Abs( ax - bx ), dy = Math.Abs( ay - by );
		int min = Math.Min( dx, dy ), max = Math.Max( dx, dy );
		return (max - min) + 1.41421356f * min;
	}

	// Find nearest free index around a target (ring scan; uses occupancy)
	public int GetAdjacentFreeIndex( int targetIdx, Predicate<int> extraOk = null, int maxRadius = 35 )
	{
		if ( !Board.IsValidIndex( targetIdx ) ) return -1;

		Board.FromIndex( targetIdx, out int x0, out int y0, out int z0 );

		for ( int r = 1; r <= maxRadius; r++ )
		{
			int best = -1; float bestD = float.MaxValue;

			for ( int dx = -r; dx <= r; dx++ )
			{
				int nx1 = x0 + dx, ny1 = y0 + (r - Math.Abs( dx ));
				int nx2 = x0 + dx, ny2 = y0 - (r - Math.Abs( dx ));

				Try( nx1, ny1 ); if ( ny1 != ny2 ) Try( nx2, ny2 );
			}

			if ( best != -1 ) return best;

			void Try( int x, int y )
			{
				if ( !Board.IsInBounds( x, y ) ) return;

				int i = Board.Index( x, y, z0 );
				ref readonly TileData td = ref Board.Data.RefAtIndex( i );

				// project rule: not walkable if Hallway flag (adjust to your rule)
				if ( !TileUtils.IsWalkable( td ) ) return;

				// occupancy
				if ( Occupancy != null && Occupancy.IsBlocked( i ) ) return;

				if ( extraOk != null && !extraOk( i ) ) return;

				float d = RequestDistance( targetIdx, i );
				if ( d < bestD ) { bestD = d; best = i; }
			}
		}
		return -1;
	}

	// -------- Per-frame queued processing --------
	protected override void OnUpdate()
	{
		// Auto-invalidate path + reachable caches when occupancy changes
		int occVer = Occupancy?.Version ?? _lastOccVersion;
		if ( occVer != _lastOccVersion )
		{
			_cache.Clear(); _lru.Clear(); _lruNodes.Clear();
			_accessibleCache.Clear(); _accessibleLru.Clear(); _accessibleLruNodes.Clear();
			_lastOccVersion = occVer;
		}

		int budget = MaxPathsPerFrame;
		while ( budget-- > 0 && _queue.Count > 0 )
		{
			var req = _queue.Dequeue();

			if ( TryGetCached( req.Key, out var hit ) )
			{
				req.Callback?.Invoke( CloneList( hit ) );
				continue;
			}

			var path = Pathfinder.FindPathIndices( req.StartIdx, req.EndIdx, req.UseReserve, Occupancy );
			PutCache( req.Key, path );
			req.Callback?.Invoke( path );
		}
	}

	// -------- Path cache (LRU) --------
	private bool TryGetCached( PathKey key, out List<int> path )
	{
		if ( _cache.TryGetValue( key, out path ) )
		{
			TouchLRU( key );
			return true;
		}
		return false;
	}

	private void PutCache( PathKey key, List<int> path )
	{
		if ( path == null ) return;
		var copy = CloneList( path );

		if ( _cache.ContainsKey( key ) )
		{
			_cache[key] = copy;
			TouchLRU( key );
			return;
		}

		if ( _cache.Count >= CacheCapacity )
		{
			var tail = _lru.Last;
			if ( tail != null )
			{
				_cache.Remove( tail.Value );
				_lruNodes.Remove( tail.Value );
				_lru.RemoveLast();
			}
		}

		_cache[key] = copy;
		_lruNodes[key] = _lru.AddFirst( key );
	}

	private void TouchLRU( PathKey key )
	{
		if ( _lruNodes.TryGetValue( key, out var node ) )
		{
			_lru.Remove( node );
			_lruNodes[key] = _lru.AddFirst( key );
		}
	}

	// -------- Range cache --------
	private void PutRangeCache( RangeKey key, List<int> list )
	{
		if ( list == null ) return;
		var copy = CloneList( list );

		if ( _rangeCache.ContainsKey( key ) ) { _rangeCache[key] = copy; TouchRangeLRU( key ); return; }
		if ( _rangeCache.Count >= RangeCacheCapacity )
		{
			var tail = _rangeLru.Last;
			if ( tail != null )
			{
				_rangeCache.Remove( tail.Value );
				_rangeLruNodes.Remove( tail.Value );
				_rangeLru.RemoveLast();
			}
		}
		_rangeCache[key] = copy;
		_rangeLruNodes[key] = _rangeLru.AddFirst( key );
	}

	private void TouchRangeLRU( RangeKey key )
	{
		if ( _rangeLruNodes.TryGetValue( key, out var node ) )
		{
			_rangeLru.Remove( node );
			_rangeLruNodes[key] = _rangeLru.AddFirst( key );
		}
	}

	// -------- Accessible cache --------
	private void PutAccessibleCache( ReachKey key, List<int> list )
	{
		if ( list == null ) return;
		var copy = CloneList( list );

		if ( _accessibleCache.ContainsKey( key ) ) { _accessibleCache[key] = copy; TouchAccessibleLRU( key ); return; }
		if ( _accessibleCache.Count >= AccessibleCacheCapacity )
		{
			var tail = _accessibleLru.Last;
			if ( tail != null )
			{
				_accessibleCache.Remove( tail.Value );
				_accessibleLruNodes.Remove( tail.Value );
				_accessibleLru.RemoveLast();
			}
		}
		_accessibleCache[key] = copy;
		_accessibleLruNodes[key] = _accessibleLru.AddFirst( key );
	}

	private void TouchAccessibleLRU( ReachKey key )
	{
		if ( _accessibleLruNodes.TryGetValue( key, out var node ) )
		{
			_accessibleLru.Remove( node );
			_accessibleLruNodes[key] = _accessibleLru.AddFirst( key );
		}
	}

	// -------- Helpers --------
	private static List<int> CloneList( List<int> p ) => p == null ? null : new List<int>( p );

	private bool ValidateInputs( int startIdx, int endIdx )
	{
		if ( Pathfinder == null ) { Log.Error( "AStarManager: pathfinder not initialized." ); return false; }
		return Board.IsValidIndex( startIdx ) && Board.IsValidIndex( endIdx );
	}

	private PathKey MakeKey( int sIdx, int eIdx, bool reserve, int occVersion )
		=> new PathKey( sIdx, eIdx, reserve ? 1 : 0, BoardVersion, occVersion );

	// -------- Internal types --------
	private readonly struct PathRequest
	{
		public readonly PathKey Key;
		public readonly int StartIdx, EndIdx;
		public readonly bool UseReserve;
		public readonly Action<List<int>> Callback;

		public PathRequest( PathKey key, int startIdx, int endIdx, bool useReserve, Action<List<int>> cb )
		{
			Key = key; StartIdx = startIdx; EndIdx = endIdx; UseReserve = useReserve; Callback = cb;
		}
	}

	private readonly struct PathKey : IEquatable<PathKey>
	{
		public readonly int SIdx, EIdx;
		public readonly byte Reserve;
		public readonly int Version;     // board static version
		public readonly int OccVersion;  // occupancy version

		public PathKey( int sIdx, int eIdx, int reserve, int version, int occVersion )
		{
			SIdx = sIdx; EIdx = eIdx; Reserve = (byte)reserve; Version = version; OccVersion = occVersion;
		}

		public bool Equals( PathKey other )
			=> SIdx == other.SIdx && EIdx == other.EIdx && Reserve == other.Reserve
			&& Version == other.Version && OccVersion == other.OccVersion;

		public override bool Equals( object obj ) => obj is PathKey o && Equals( o );

		public override int GetHashCode()
		{
			unchecked
			{
				int h = SIdx;
				h = (h * 16777619) ^ EIdx;
				h = (h * 16777619) ^ Reserve;
				h = (h * 16777619) ^ Version;
				h = (h * 16777619) ^ OccVersion;
				return h;
			}
		}
	}

	private readonly struct RangeKey : IEquatable<RangeKey>
	{
		public readonly int StartIdx;
		public readonly short Range;
		public readonly int Version;

		public RangeKey( int startIdx, int range, int version )
		{ StartIdx = startIdx; Range = (short)range; Version = version; }

		public bool Equals( RangeKey o ) => StartIdx == o.StartIdx && Range == o.Range && Version == o.Version;
		public override bool Equals( object obj ) => obj is RangeKey o && Equals( o );
		public override int GetHashCode() { unchecked { int h = StartIdx; h = (h * 16777619) ^ Range; h = (h * 16777619) ^ Version; return h; } }
	}

	private readonly struct ReachKey : IEquatable<ReachKey>
	{
		public readonly int StartIdx;
		public readonly short TimeUnits;
		public readonly short CostPerTile;
		public readonly int Version;
		public readonly int OccVersion;

		public ReachKey( int startIdx, int t, int c, int v, int occ )
		{ StartIdx = startIdx; TimeUnits = (short)t; CostPerTile = (short)c; Version = v; OccVersion = occ; }

		public bool Equals( ReachKey o ) =>
			StartIdx == o.StartIdx && TimeUnits == o.TimeUnits && CostPerTile == o.CostPerTile
			&& Version == o.Version && OccVersion == o.OccVersion;

		public override bool Equals( object obj ) => obj is ReachKey o && Equals( o );

		public override int GetHashCode()
		{
			unchecked
			{
				int h = StartIdx;
				h = (h * 16777619) ^ TimeUnits;
				h = (h * 16777619) ^ CostPerTile;
				h = (h * 16777619) ^ Version;
				h = (h * 16777619) ^ OccVersion;
				return h;
			}
		}
	}

	public void Initialize( Board board )
	{
		if ( board == null )
		{
			Log.Error( "AStarManager.Initialize called with null board." );
			return;
		}
		Board = board;
		Pathfinder = new AStarPathFinder( board );
		Log.Info( "AStarManager initialized with board and pathfinder." );
	}
}


public interface IPathfinder
{
	// fast path (your cached sync call)
	List<int>? FindPathIndices( int startIdx, int endIdx, bool useReserve );

	// budgeted path (uses your EnqueuePath queue)
	Task<List<int>?> FindPathIndicesAsync( int startIdx, int endIdx, bool useReserve );
}



public sealed class AStarPathfinderAdapter : Component, IPathfinder
{
	private AStarManager _astar = default!;

	protected override void OnStart()
	{
		_astar = AStarManager.Instance ?? Scene.GetAllComponents<AStarManager>().FirstOrDefault();
		if ( _astar == null )
		{
			Log.Error( "AStarPathfinderAdapter: no AStarManager found." );
			Enabled = false;
		}
	}

	public List<int>? FindPathIndices( int startIdx, int endIdx, bool useReserve )
		=> _astar.RequestIndexPath( startIdx, endIdx, useReserve );

	public Task<List<int>?> FindPathIndicesAsync( int startIdx, int endIdx, bool useReserve )
	{
		var tcs = new TaskCompletionSource<List<int>?>();
		_astar.EnqueuePath( startIdx, endIdx, useReserve, path => tcs.TrySetResult( path ) );
		return tcs.Task;
	}
}

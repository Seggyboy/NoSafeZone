using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public sealed class FlowFields : Component
{
	[Property] public Board Board { get; set; }
	[Property] public int MaxJobsPerFrame { get; set; } = 2;
	[Property] public int MaxNodeExpansionsPerFrame { get; set; } = 6000;
	[Property] public int CacheCapacity { get; set; } = 32;
	[Property] public int WindowPadding { get; set; } = 8;

	// Bump when walls/doors/etc change
	public int BoardVersion { get; private set; } = 1;

	public struct GoalKey : IEquatable<GoalKey>
	{
		public int TargetIdx;
		public int Version; // board version
		public int Window;  // maxSteps+padding

		public bool Equals( GoalKey o ) => TargetIdx == o.TargetIdx && Version == o.Version && Window == o.Window;
		public override bool Equals( object obj ) => obj is GoalKey o && Equals( o );
		public override int GetHashCode() { unchecked { int h = TargetIdx; h = (h * 16777619) ^ Version; h = (h * 16777619) ^ Window; return h; } }
	}

	// Cache: goal -> field
	private readonly Dictionary<GoalKey, PackedFlowField> _cache = new();
	private readonly LinkedList<GoalKey> _lru = new();
	private readonly Dictionary<GoalKey, LinkedListNode<GoalKey>> _lruNodes = new();

	// Jobs being built incrementally
	private readonly List<FlowFieldJob> _jobs = new();

	protected override void OnStart()
	{
		Board ??= Scene.GetAllComponents<Board>().FirstOrDefault();

	}

	/// Call when static map geometry changes (doors toggle, walls updated, etc).
	public void InvalidateAll()
	{
		_cache.Clear(); _lru.Clear(); _lruNodes.Clear();
		foreach ( var j in _jobs ) j.Cancelled = true;
		_jobs.Clear();
		BoardVersion++;
	}

	/// Request a field for a goal. If not ready yet, it will be built in the background (per-frame budget).
	/// Returns the best available field (may be null until first slices finish).
	public PackedFlowField GetOrRequestField( int targetIdx, int maxSteps )
	{
		if ( Board == null || !Board.IsValidIndex( targetIdx ) ) return null;

		int window = Math.Max( 1, maxSteps + WindowPadding );
		var key = new GoalKey { TargetIdx = targetIdx, Version = BoardVersion, Window = window };

		if ( _cache.TryGetValue( key, out var ff ) )
		{
			TouchLRU( key );
			return ff;
		}

		// Already building?
		if ( _jobs.Any( j => j.Key.Equals( key ) ) )
			return null;

		// Create a new incremental job
		var job = new FlowFieldJob( key, Board, window );
		_jobs.Add( job );
		return null;
	}

	protected override void OnUpdate()
	{
		if ( _jobs.Count == 0 ) return;

		int jobsThisFrame = MaxJobsPerFrame;
		int expansionsLeft = MaxNodeExpansionsPerFrame;

		for ( int i = _jobs.Count - 1; i >= 0 && jobsThisFrame > 0 && expansionsLeft > 0; i-- )
		{
			var job = _jobs[i];
			if ( job.Cancelled ) { _jobs.RemoveAt( i ); continue; }

			int used = job.Step( expansionsLeft );
			expansionsLeft -= used;

			if ( job.Done )
			{
				PutCache( job.Key, job.SealAndTake() );
				_jobs.RemoveAt( i );
			}
			jobsThisFrame--;
		}
	}

	private void PutCache( GoalKey key, PackedFlowField field )
	{
		if ( field == null ) return;

		// LRU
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
		_cache[key] = field;
		_lruNodes[key] = _lru.AddFirst( key );
	}

	private void TouchLRU( GoalKey key )
	{
		if ( _lruNodes.TryGetValue( key, out var node ) )
		{
			_lru.Remove( node );
			_lruNodes[key] = _lru.AddFirst( key );
		}
	}
}


public sealed class PackedFlowField
{
	// Distances in steps; ushort.MaxValue == unreachable
	public readonly ushort[] Dist;
	// 0 = none; 1..8 = N,NE,E,SE,S,SW,W,NW
	public readonly byte[] Dir;
	// Window info (so readers can cheaply reject)
	public readonly int CenterIdx;
	public readonly int WindowSteps; // radius (steps)
	public readonly int Width, Length, Height;

	public PackedFlowField( int total, int width, int length, int height, int centerIdx, int windowSteps )
	{
		Dist = new ushort[total];
		Dir = new byte[total];
		for ( int i = 0; i < total; i++ ) Dist[i] = ushort.MaxValue;
		Width = width; Length = length; Height = Math.Max( 1, height );
		CenterIdx = centerIdx;
		WindowSteps = windowSteps;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool Reachable( int i ) => Dist != null && i >= 0 && i < Dist.Length && Dist[i] != ushort.MaxValue;

	/// Simple window test (Manhattan)
	public bool RoughlyCovers( int idx, Board board )
	{
		board.FromIndex( CenterIdx, out int cx, out int cy, out int cz );
		board.FromIndex( idx, out int x, out int y, out int z );
		int dx = Math.Abs( x - cx ), dy = Math.Abs( y - cy );
		return (dx + dy) <= (WindowSteps + 1);
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static (int dx, int dy) Dir8ToVec( byte dirCode )
	{
		return dirCode switch
		{
			1 => (0, 1), // N
			2 => (1, 1), // NE
			3 => (1, 0), // E
			4 => (1, -1), // SE
			5 => (0, -1), // S
			6 => (-1, -1), // SW
			7 => (-1, 0), // W
			8 => (-1, 1), // NW
			_ => (0, 0)
		};
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static byte VecToDir8( int dx, int dy )
	{
		if ( dx == 0 && dy > 0 ) return 1;
		if ( dx > 0 && dy > 0 ) return 2;
		if ( dx > 0 && dy == 0 ) return 3;
		if ( dx > 0 && dy < 0 ) return 4;
		if ( dx == 0 && dy < 0 ) return 5;
		if ( dx < 0 && dy < 0 ) return 6;
		if ( dx < 0 && dy == 0 ) return 7;
		if ( dx < 0 && dy > 0 ) return 8;
		return 0;
	}
}




public sealed class MinHeap
{
	private int[] _nodes;
	private float[] _prio;
	private int _count;

	public int Count => _count;

	public MinHeap( int initialCapacity = 256 )
	{
		_nodes = new int[initialCapacity];
		_prio = new float[initialCapacity];
		_count = 0;
	}

	public void Push( int node, float priority )
	{
		if ( _count == _nodes.Length ) Grow();
		int i = _count++;
		_nodes[i] = node;
		_prio[i] = priority;
		SiftUp( i );
	}

	public bool TryPop( out int node, out float priority )
	{
		if ( _count == 0 ) { node = default; priority = default; return false; }
		node = _nodes[0];
		priority = _prio[0];
		int last = --_count;
		if ( last >= 0 )
		{
			_nodes[0] = _nodes[last];
			_prio[0] = _prio[last];
			SiftDown( 0 );
		}
		return true;
	}

	private void Grow()
	{
		int n = _nodes.Length * 2;
		Array.Resize( ref _nodes, n );
		Array.Resize( ref _prio, n );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void SiftUp( int i )
	{
		while ( i > 0 )
		{
			int p = (i - 1) >> 1;
			if ( _prio[i] >= _prio[p] ) break;
			Swap( i, p );
			i = p;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void SiftDown( int i )
	{
		while ( true )
		{
			int l = i * 2 + 1, r = l + 1, smallest = i;
			if ( l < _count && _prio[l] < _prio[smallest] ) smallest = l;
			if ( r < _count && _prio[r] < _prio[smallest] ) smallest = r;
			if ( smallest == i ) break;
			Swap( i, smallest );
			i = smallest;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void Swap( int a, int b )
	{
		(_nodes[a], _nodes[b]) = (_nodes[b], _nodes[a]);
		(_prio[a], _prio[b]) = (_prio[b], _prio[a]);
	}
}

public static class FlowRead
{
	/// Choose the next index from current, preferring the field direction; if occupied, try lateral fallbacks by smallest Dist.
	public static int PickNextIndex( PackedFlowField ff, Board board, OccupancyMap occ, int currentIdx )
	{
		if ( ff == null || !board.IsValidIndex( currentIdx ) || !ff.Reachable( currentIdx ) ) return currentIdx;

		byte d = ff.Dir[currentIdx];
		if ( d == 0 ) return currentIdx; // at goal or no flow

		board.FromIndex( currentIdx, out int cx, out int cy, out int cz );
		var (dx, dy) = PackedFlowField.Dir8ToVec( d );

		int best = Try( cx + dx, cy + dy );
		if ( best >= 0 && !IsOcc( best ) ) return best;

		// lateral options around the main dir (up to 4 candidates)
		int cand1 = Try( cx + dx, cy );     // orth-x
		int cand2 = Try( cx, cy + dy );     // orth-y
		int cand3 = Try( cx + dx, cy - dy );// slight alternate
		int cand4 = Try( cx - dx, cy + dy );

		int chosen = ChooseByDist( cand1, cand2, cand3, cand4 );
		return chosen >= 0 ? chosen : currentIdx;

		int Try( int x, int y )
		{
			if ( !board.IsInBounds( x, y ) ) return -1;
			int idx = board.Index( x, y, cz );
			return ff.Reachable( idx ) ? idx : -1;
		}
		bool IsOcc( int idx ) => occ != null && occ.IsBlocked( idx );

		int ChooseByDist( params int[] candidates )
		{
			int bestIdx = -1; ushort bestDist = ushort.MaxValue;
			for ( int i = 0; i < candidates.Length; i++ )
			{
				int c = candidates[i];
				if ( c < 0 || IsOcc( c ) ) continue;
				ushort d0 = ff.Dist[c];
				if ( d0 < bestDist ) { bestDist = d0; bestIdx = c; }
			}
			return bestIdx;
		}
	}
}




public sealed class FlowFieldJob
{
	public readonly FlowFields.GoalKey Key;
	public bool Done { get; private set; }
	public bool Cancelled { get; set; }

	private readonly Board _board;
	private readonly BoardData _bd;
	private readonly int _window;

	private readonly PackedFlowField _ff;
	private readonly float[] _cost; // build-only
	private readonly MinHeap _heap;

	// Neighbor data (8 directions)
	private readonly int[] _nOff = new int[8];
	private readonly float[] _nCost = new float[8];

	public FlowFieldJob( FlowFields.GoalKey key, Board board, int windowSteps )
	{
		Key = key;
		_board = board;
		_bd = board.Data;
		_window = windowSteps;

		int total = _bd.Tiles.Length;
		_ff = new PackedFlowField( total, _bd.Width, _bd.Length, _bd.Height, key.TargetIdx, windowSteps );
		_cost = new float[total];
		for ( int i = 0; i < total; i++ ) _cost[i] = float.PositiveInfinity;

		_heap = new MinHeap( initialCapacity: Math.Min( 4096, total / 8 + 1 ) );

		// Set neighbor offsets (2D, single layer)
		_nOff[0] = +_bd.Width; _nCost[0] = 1f;         // N
		_nOff[1] = +_bd.Width + 1; _nCost[1] = 1.41421356f;// NE
		_nOff[2] = +1; _nCost[2] = 1f;         // E
		_nOff[3] = -_bd.Width + 1; _nCost[3] = 1.41421356f;// SE
		_nOff[4] = -_bd.Width; _nCost[4] = 1f;         // S
		_nOff[5] = -_bd.Width - 1; _nCost[5] = 1.41421356f;// SW
		_nOff[6] = -1; _nCost[6] = 1f;         // W
		_nOff[7] = +_bd.Width - 1; _nCost[7] = 1.41421356f;// NW

		// Seed
		_cost[key.TargetIdx] = 0f;
		_ff.Dist[key.TargetIdx] = 0;
		_ff.Dir[key.TargetIdx] = 0; // none at target
		_heap.Push( key.TargetIdx, 0f );
	}

	/// Advance Dijkstra by at most "budget" node pops. Returns how many pops used.
	public int Step( int budget )
	{
		if ( Done || Cancelled ) return 0;
		int used = 0;

		while ( used < budget && _heap.TryPop( out int cur, out float curCost ) )
		{
			used++;

			// If we popped a stale entry, skip
			if ( curCost > _cost[cur] ) continue;

			int curDist = _ff.Dist[cur];
			if ( curDist >= _window ) continue;

			_board.FromIndex( cur, out int cx, out int cy, out int cz );

			// Explore 8 neighbors (structural only)
			for ( int d = 0; d < 8; d++ )
			{
				int nei = cur + _nOff[d];

				if ( !InBounds2D( nei, cx, cy, d ) ) continue;
				if ( !CanCrossFast( cur, nei ) ) continue;

				float newCost = curCost + _nCost[d];
				if ( newCost >= _cost[nei] ) continue;

				_cost[nei] = newCost;
				_ff.Dist[nei] = (ushort)(curDist + 1);

				// dir from neighbor -> current (toward goal)
				_board.FromIndex( nei, out int nx, out int ny, out _ );
				int dx = Math.Clamp( cx - nx, -1, 1 );
				int dy = Math.Clamp( cy - ny, -1, 1 );
				_ff.Dir[nei] = PackedFlowField.VecToDir8( dx, dy );

				_heap.Push( nei, newCost );
			}
		}

		if ( _heap.Count == 0 ) Done = true;
		return used;
	}

	public PackedFlowField SealAndTake()
	{
		return _ff; // already packed
	}

	// --- Fast bounds for 2D neighbors (avoid FromIndex for each) ---
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool InBounds2D( int nei, int cx, int cy, int dir )
	{
		// guard global array bounds
		if ( (uint)nei >= (uint)_ff.Dist.Length ) return false;

		// guard row wrapping for E/W and diagonals
		// dir codes: 0:N,1:NE,2:E,3:SE,4:S,5:SW,6:W,7:NW
		if ( dir == 2 || dir == 3 ) // E or SE
			return cx + 1 < _bd.Width;
		if ( dir == 6 || dir == 5 ) // W or SW
			return cx - 1 >= 0;
		if ( dir == 0 || dir == 1 || dir == 7 ) // N, NE, NW
			return cy + 1 < _bd.Length;
		if ( dir == 4 || dir == 3 || dir == 5 ) // S, SE, SW
			return cy - 1 >= 0;

		return true;
	}

	// --- Structural passability (no occupancy) ---
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool CanCrossFast( int aIdx, int bIdx )
	{
		ref readonly TileData a = ref _bd.RefAtIndex( aIdx );
		ref readonly TileData b = ref _bd.RefAtIndex( bIdx );
		if ( !IsWalkable( a ) || !IsWalkable( b ) ) return false;

		// Doors allow
		if ( a.HasFlag( TileFlags.Door ) || b.HasFlag( TileFlags.Door ) ) return true;

		_bd.FromIndex( aIdx, out int ax, out int ay, out _ );
		_bd.FromIndex( bIdx, out int bx, out int by, out _ );
		int dx = Math.Clamp( bx - ax, -1, 1 );
		int dy = Math.Clamp( by - ay, -1, 1 );

		// Orthogonal edges
		if ( dx == 1 && (b.HasFlag( TileFlags.WestWall ) || a.HasFlag( TileFlags.EastWall )) ) return false;
		if ( dx == -1 && (b.HasFlag( TileFlags.EastWall ) || a.HasFlag( TileFlags.WestWall )) ) return false;
		if ( dy == 1 && (b.HasFlag( TileFlags.SouthWall ) || a.HasFlag( TileFlags.NorthWall )) ) return false;
		if ( dy == -1 && (b.HasFlag( TileFlags.NorthWall ) || a.HasFlag( TileFlags.SouthWall )) ) return false;

		// Diagonal corner cut: both legs must be passable
		if ( dx != 0 && dy != 0 )
		{
			int legX = _bd.Index( ax + dx, ay, 0 );
			int legY = _bd.Index( ax, ay + dy, 0 );
			if ( !EdgeClear( aIdx, legX ) ) return false;
			if ( !EdgeClear( aIdx, legY ) ) return false;
		}
		return true;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool EdgeClear( int aIdx, int bIdx )
	{
		ref readonly TileData a = ref _bd.RefAtIndex( aIdx );
		ref readonly TileData b = ref _bd.RefAtIndex( bIdx );
		if ( !IsWalkable( a ) || !IsWalkable( b ) ) return false;
		if ( a.HasFlag( TileFlags.Door ) || b.HasFlag( TileFlags.Door ) ) return true;

		_bd.FromIndex( aIdx, out int ax, out int ay, out _ );
		_bd.FromIndex( bIdx, out int bx, out int by, out _ );
		int dx = Math.Clamp( bx - ax, -1, 1 );
		int dy = Math.Clamp( by - ay, -1, 1 );

		if ( dx == 1 && (b.HasFlag( TileFlags.WestWall ) || a.HasFlag( TileFlags.EastWall )) ) return false;
		if ( dx == -1 && (b.HasFlag( TileFlags.EastWall ) || a.HasFlag( TileFlags.WestWall )) ) return false;
		if ( dy == 1 && (b.HasFlag( TileFlags.SouthWall ) || a.HasFlag( TileFlags.NorthWall )) ) return false;
		if ( dy == -1 && (b.HasFlag( TileFlags.NorthWall ) || a.HasFlag( TileFlags.SouthWall )) ) return false;
		return true;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private static bool IsWalkable( in TileData td )
		=> !td.HasFlag( TileFlags.Hallway ); // keep your project’s rule
}



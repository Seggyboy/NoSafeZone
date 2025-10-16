using Sandbox;
using System;
using System.Collections.Generic;

public sealed class AStarPathFinder
{
	private readonly Board Board;

	// Octile metric
	private const float CARD = 1f;               // N,S,E,W
	private const float DIAG = 1.41421356f;      // diagonals

	public AStarPathFinder( Board board )
	{
		Board = board;
	}

	// ----------------------------------------------------------------
	// PATH (A*) — returns indices from start → goal (inclusive)
	// ----------------------------------------------------------------
	public List<int> FindPathIndices( int startIdx, int goalIdx, bool useReserve, OccupancyMap occ = null )
	{
		if ( !Board.IsValidIndex( startIdx ) || !Board.IsValidIndex( goalIdx ) || Board.Data == null )
			return null;

		int size = Board.Data.Tiles.Length;

		var gScore = new float[size];
		var fScore = new float[size];
		var came = new int[size];
		var closed = new bool[size];

		for ( int i = 0; i < size; i++ )
		{
			gScore[i] = float.PositiveInfinity;
			fScore[i] = float.PositiveInfinity;
			came[i] = -1;
		}

		gScore[startIdx] = 0f;
		fScore[startIdx] = Heuristic( startIdx, goalIdx );

		var open = new MinHeap( size );
		open.Push( startIdx, fScore[startIdx] );

		int bestSoFar = startIdx;
		float bestH = fScore[startIdx];

		while ( open.Count > 0 )
		{
			var (current, fPri) = open.Pop();

			if ( closed[current] ) continue; // skip stale
			closed[current] = true;

			if ( current == goalIdx )
				return Reconstruct( came, current );

			foreach ( var nei in GetNeighborsIndices( current, useReserve, occ ) )
			{
				if ( closed[nei] ) continue;

				float tentative = gScore[current] + StepCost( current, nei );

				if ( tentative < gScore[nei] )
				{
					came[nei] = current;
					gScore[nei] = tentative;

					float h = Heuristic( nei, goalIdx );
					float f = tentative + h;
					fScore[nei] = f;
					open.Push( nei, f );

					if ( h < bestH ) { bestH = h; bestSoFar = nei; }
				}
			}
		}

		// fallback: go as close as we managed
		return (bestSoFar != startIdx) ? Reconstruct( came, bestSoFar ) : null;
	}

	// ----------------------------------------------------------------
	// RANGE (pure geometry, ignores walls/occupancy, 8-neighborhood)
	// ----------------------------------------------------------------
	public List<int> GetTilesInRangeIndices( int startIdx, int range )
	{
		var list = new List<int>( 64 );
		if ( !Board.IsValidIndex( startIdx ) ) return list;

		var q = new Queue<(int i, int d)>( 64 );
		var seen = new HashSet<int>();

		q.Enqueue( (startIdx, 0) );
		seen.Add( startIdx );

		Board.FromIndex( startIdx, out int sx, out int sy, out int sz );

		while ( q.Count > 0 )
		{
			var (cur, dist) = q.Dequeue();
			if ( dist > range ) continue;

			list.Add( cur );
			Board.FromIndex( cur, out int cx, out int cy, out int cz );

			for ( int dy = -1; dy <= 1; dy++ )
				for ( int dx = -1; dx <= 1; dx++ )
				{
					if ( dx == 0 && dy == 0 ) continue;
					int nx = cx + dx, ny = cy + dy;
					if ( !Board.IsInBounds( nx, ny ) ) continue;

					int ni = Board.Index( nx, ny, cz );
					if ( !seen.Add( ni ) ) continue;
					q.Enqueue( (ni, dist + 1) );
				}
		}
		return list;
	}

	// ----------------------------------------------------------------
	// ACCESSIBLE (Dijkstra with uniform per-step TU cost + structure/occ)
	// ----------------------------------------------------------------
	public List<int> GetAccessibleTilesIndices( int startIdx, int timeUnits, int costPerTile, OccupancyMap occ = null )
	{
		var res = new List<int>( 64 );
		if ( !Board.IsValidIndex( startIdx ) || timeUnits < 0 || costPerTile <= 0 ) return res;

		var best = new Dictionary<int, int> { [startIdx] = 0 };
		var open = new MinHeap( 64 );
		open.Push( startIdx, 0 );

		while ( open.Count > 0 )
		{
			var (cur, pri) = open.Pop();
			int curCost = best[cur];
			if ( curCost > timeUnits ) continue;

			res.Add( cur );

			foreach ( var nei in GetNeighborsIndices( cur, useReserve: false, occ ) )
			{
				int newCost = curCost + costPerTile;
				if ( newCost > timeUnits ) continue;

				if ( !best.TryGetValue( nei, out int old ) || newCost < old )
				{
					best[nei] = newCost;
					open.Push( nei, newCost );
				}
			}
		}
		return res;
	}

	// =================================================================
	// Neighbor expansion (structure + occupancy)
	// =================================================================
	private IEnumerable<int> GetNeighborsIndices( int fromIdx, bool useReserve, OccupancyMap occ )
	{
		Board.FromIndex( fromIdx, out int fx, out int fy, out int fz );

		for ( int dy = -1; dy <= 1; dy++ )
		{
			for ( int dx = -1; dx <= 1; dx++ )
			{
				if ( dx == 0 && dy == 0 ) continue;

				int nx = fx + dx, ny = fy + dy;
				if ( !Board.IsInBounds( nx, ny ) ) continue;

				int toIdx = Board.Index( nx, ny, fz );

				// Structural walkability between tiles (walls/doors/diagonals)
				if ( !CanEnter( fromIdx, toIdx ) ) continue;

				// Terrain-level walkability (e.g., Hallway rule, mud, etc.)
				ref readonly TileData toTd = ref Board.Data.RefAtIndex( toIdx );
				if ( !IsWalkable( toTd ) ) continue;

				// Occupancy (treat any occupant as blocking here; if you implement reservations, allow your mover)
				if ( occ != null && occ.IsBlocked( toIdx ) ) continue;

				yield return toIdx;
			}
		}
	}

	// Your project’s basic terrain walkability (keep consistent everywhere)
	private static bool IsWalkable( in TileData td )
	{
		// Example rule used earlier: Hallway is not walkable for pathing
		return !td.HasFlag( TileFlags.Hallway );
	}

	// Edge-aware movement; diagonal corner-cut prevention
	private bool CanEnter( int fromIdx, int toIdx )
	{
		ref readonly TileData from = ref Board.Data.RefAtIndex( fromIdx );
		ref readonly TileData to = ref Board.Data.RefAtIndex( toIdx );

		// Doors always allow crossing
		if ( from.HasFlag( TileFlags.Door ) || to.HasFlag( TileFlags.Door ) )
			return true;

		Board.FromIndex( fromIdx, out int fx, out int fy, out _ );
		Board.FromIndex( toIdx, out int tx, out int ty, out _ );

		int dx = Math.Clamp( tx - fx, -1, 1 );
		int dy = Math.Clamp( ty - fy, -1, 1 );

		// Orthogonal edge walls
		if ( dx == 1 && (to.HasFlag( TileFlags.WestWall ) || from.HasFlag( TileFlags.EastWall )) ) return false;
		if ( dx == -1 && (to.HasFlag( TileFlags.EastWall ) || from.HasFlag( TileFlags.WestWall )) ) return false;
		if ( dy == 1 && (to.HasFlag( TileFlags.SouthWall ) || from.HasFlag( TileFlags.NorthWall )) ) return false;
		if ( dy == -1 && (to.HasFlag( TileFlags.NorthWall ) || from.HasFlag( TileFlags.SouthWall )) ) return false;

		// Diagonal corner-cut: both orthogonal legs must be crossable from 'fromIdx'
		if ( dx != 0 && dy != 0 )
		{
			int midX = Board.Index( fx + dx, fy, 0 );
			int midY = Board.Index( fx, fy + dy, 0 );
			if ( !CanCrossEdge( fromIdx, midX ) ) return false;
			if ( !CanCrossEdge( fromIdx, midY ) ) return false;
		}
		return true;
	}

	private bool CanCrossEdge( int aIdx, int bIdx )
	{
		ref readonly TileData a = ref Board.Data.RefAtIndex( aIdx );
		ref readonly TileData b = ref Board.Data.RefAtIndex( bIdx );

		// Doors always allow crossing
		if ( a.HasFlag( TileFlags.Door ) || b.HasFlag( TileFlags.Door ) )
			return true;

		// Terrain walkable on both sides
		if ( !IsWalkable( a ) || !IsWalkable( b ) ) return false;

		Board.FromIndex( aIdx, out int ax, out int ay, out _ );
		Board.FromIndex( bIdx, out int bx, out int by, out _ );

		int dx = Math.Clamp( bx - ax, -1, 1 );
		int dy = Math.Clamp( by - ay, -1, 1 );

		if ( dx == 1 && (b.HasFlag( TileFlags.WestWall ) || a.HasFlag( TileFlags.EastWall )) ) return false;
		if ( dx == -1 && (b.HasFlag( TileFlags.EastWall ) || a.HasFlag( TileFlags.WestWall )) ) return false;
		if ( dy == 1 && (b.HasFlag( TileFlags.SouthWall ) || a.HasFlag( TileFlags.NorthWall )) ) return false;
		if ( dy == -1 && (b.HasFlag( TileFlags.NorthWall ) || a.HasFlag( TileFlags.SouthWall )) ) return false;

		return true;
	}

	// ----------------------------------------------------------------
	// Heuristic / step cost / path reconstruction
	// ----------------------------------------------------------------
	private float Heuristic( int aIdx, int bIdx )
	{
		Board.FromIndex( aIdx, out int ax, out int ay, out _ );
		Board.FromIndex( bIdx, out int bx, out int by, out _ );
		int dx = Math.Abs( ax - bx ), dy = Math.Abs( ay - by );
		int min = Math.Min( dx, dy ), max = Math.Max( dx, dy );
		return DIAG * min + CARD * (max - min);
	}

	private float StepCost( int aIdx, int bIdx )
	{
		Board.FromIndex( aIdx, out int ax, out int ay, out _ );
		Board.FromIndex( bIdx, out int bx, out int by, out _ );
		int dx = Math.Abs( ax - bx ), dy = Math.Abs( ay - by );
		return (dx + dy == 1) ? CARD : DIAG;
	}

	private static List<int> Reconstruct( int[] cameFrom, int end )
	{
		var path = new List<int>( 64 );
		for ( int cur = end; cur != -1; cur = cameFrom[cur] )
			path.Add( cur );
		path.Reverse();
		return path;
	}

	// Simple int→float min-heap
	private sealed class MinHeap
	{
		private (int i, float p)[] a;
		public int Count { get; private set; }

		public MinHeap( int cap ) { a = new (int, float)[Math.Max( cap, 16 )]; }

		public void Push( int i, float p )
		{
			if ( Count == a.Length ) Array.Resize( ref a, a.Length * 2 );
			int k = Count++;
			a[k] = (i, p);
			Up( k );
		}

		public (int i, float p) Pop()
		{
			var top = a[0];
			a[0] = a[--Count];
			Down( 0 );
			return top;
		}

		private void Up( int i )
		{
			while ( i > 0 )
			{
				int p = (i - 1) >> 1;
				if ( a[p].p <= a[i].p ) break;
				(a[p], a[i]) = (a[i], a[p]);
				i = p;
			}
		}
		private void Down( int i )
		{
			while ( true )
			{
				int l = i * 2 + 1, r = l + 1, s = i;
				if ( l < Count && a[l].p < a[s].p ) s = l;
				if ( r < Count && a[r].p < a[s].p ) s = r;
				if ( s == i ) break;
				(a[s], a[i]) = (a[i], a[s]);
				i = s;
			}
		}
	}
}

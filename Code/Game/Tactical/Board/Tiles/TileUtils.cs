using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

// Utils that operate on the data-only grid (Board.Data / TileData[]).
public static class TileUtils
{
	// -------- Movement / blocking -------------------------------------------------------

	/// True if the edge between fromIdx -> toIdx is blocked by a wall (doors allow pass-through).
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static bool IsBlockedByWall( BoardData bd, int fromIdx, int toIdx, bool allowDoors = true )
	{
		ref readonly TileData from = ref bd.RefAtIndex( fromIdx );
		ref readonly TileData to = ref bd.RefAtIndex( toIdx );

		// doors on either side let you cross the edge
		if ( allowDoors && (from.HasFlag( TileFlags.Door ) || to.HasFlag( TileFlags.Door )) )
			return false;

		bd.FromIndex( fromIdx, out int fx, out int fy, out _ );
		bd.FromIndex( toIdx, out int tx, out int ty, out _ );

		int dx = Math.Clamp( tx - fx, -1, 1 );
		int dy = Math.Clamp( ty - fy, -1, 1 );

		if ( dx == 1 ) return to.HasFlag( TileFlags.WestWall ) || from.HasFlag( TileFlags.EastWall );
		if ( dx == -1 ) return to.HasFlag( TileFlags.EastWall ) || from.HasFlag( TileFlags.WestWall );
		if ( dy == 1 ) return to.HasFlag( TileFlags.SouthWall ) || from.HasFlag( TileFlags.NorthWall );
		if ( dy == -1 ) return to.HasFlag( TileFlags.NorthWall ) || from.HasFlag( TileFlags.SouthWall );

		// same index or non-8-neighbor; treat as not blocked
		return false;
	}

	/// Structure-only enterability (no occupancy). For diagonals, requires both orthogonal legs be enterable.
	public static bool CanEnter( BoardData bd, int fromIdx, int toIdx, bool allowDoors = true )
	{
		ref readonly TileData from = ref bd.RefAtIndex( fromIdx );
		ref readonly TileData to = ref bd.RefAtIndex( toIdx );

		if ( !IsWalkable( from ) || !IsWalkable( to ) )
			return false;

		// doors on either tile allow enter
		if ( allowDoors && (from.HasFlag( TileFlags.Door ) || to.HasFlag( TileFlags.Door )) )
			return true;

		if ( IsBlockedByWall( bd, fromIdx, toIdx, allowDoors ) )
			return false;

		// Diagonal corner-cut prevention: both orthogonal legs must be enterable.
		bd.FromIndex( fromIdx, out int fx, out int fy, out int fz );
		bd.FromIndex( toIdx, out int tx, out int ty, out _ );

		int dx = Math.Clamp( tx - fx, -1, 1 );
		int dy = Math.Clamp( ty - fy, -1, 1 );

		if ( dx != 0 && dy != 0 )
		{
			int legX = bd.Index( fx + dx, fy, fz );
			int legY = bd.Index( fx, fy + dy, fz );
			if ( IsBlockedByWall( bd, fromIdx, legX, allowDoors ) ) return false;
			if ( IsBlockedByWall( bd, fromIdx, legY, allowDoors ) ) return false;

			// also require those leg tiles themselves be walkable
			if ( !IsWalkable( bd.RefAtIndex( legX ) ) || !IsWalkable( bd.RefAtIndex( legY ) ) ) return false;
		}

		return true;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static bool IsWalkable( in TileData td )
	{
		// keep this in sync with your project rules
		return !td.HasFlag( TileFlags.Hallway ); // example from your code
	}

	// -------- Neighborhood helpers ------------------------------------------------------

	/// 4-connected neighbors as LUT indices (within bounds only).
	public static IEnumerable<int> Neighbors4( Board board, int idx )
	{
		board.FromIndex( idx, out int x, out int y, out int z );
		if ( board.IsInBounds( x + 1, y ) ) yield return board.Index( x + 1, y, z );
		if ( board.IsInBounds( x - 1, y ) ) yield return board.Index( x - 1, y, z );
		if ( board.IsInBounds( x, y + 1 ) ) yield return board.Index( x, y + 1, z );
		if ( board.IsInBounds( x, y - 1 ) ) yield return board.Index( x, y - 1, z );
	}

	/// 8-connected neighbors as LUT indices (within bounds only).
	public static IEnumerable<int> Neighbors8( Board board, int idx )
	{
		board.FromIndex( idx, out int x, out int y, out int z );
		for ( int dy = -1; dy <= 1; dy++ )
			for ( int dx = -1; dx <= 1; dx++ )
			{
				if ( dx == 0 && dy == 0 ) continue;
				int nx = x + dx, ny = y + dy;
				if ( board.IsInBounds( nx, ny ) ) yield return board.Index( nx, ny, z );
			}
	}

	// -------- Hallway / edge flag assignment (pure flags; no GameObjects) ---------------

	/// Assigns hallway-related flags for a tile, based on which of its 4 neighbors are in the provided set.
	/// - roomEdgeIndices: set of LUT indices that form the hallway �edge� (what your older code used via roomEdges.Contains)
	/// It sets: Wall, North/West/South/EastWall, THallway/CrossHallway, OuterEdge.
	public static void AssignHallwayFlags( Board board, int idx, HashSet<int> roomEdgeIndices )
	{
		ref var td = ref board.Data.RefAtIndex( idx );

		board.FromIndex( idx, out int x, out int y, out int z );

		// Neighbor indices (cardinals)
		int nI = board.IsInBounds( x, y + 1 ) ? board.Index( x, y + 1, z ) : -1;
		int sI = board.IsInBounds( x, y - 1 ) ? board.Index( x, y - 1, z ) : -1;
		int eI = board.IsInBounds( x + 1, y ) ? board.Index( x + 1, y, z ) : -1;
		int wI = board.IsInBounds( x - 1, y ) ? board.Index( x - 1, y, z ) : -1;

		bool north = nI >= 0 && roomEdgeIndices.Contains( nI );
		bool south = sI >= 0 && roomEdgeIndices.Contains( sI );
		bool east = eI >= 0 && roomEdgeIndices.Contains( eI );
		bool west = wI >= 0 && roomEdgeIndices.Contains( wI );

		// Directional wall bits
		td.SetFlag( TileFlags.NorthWall, north );
		td.SetFlag( TileFlags.SouthWall, south );
		td.SetFlag( TileFlags.EastWall, east );
		td.SetFlag( TileFlags.WestWall, west );
		td.SetFlag( TileFlags.Wall, north || south || east || west );

		// T / Cross classification
		int count = (north ? 1 : 0) + (south ? 1 : 0) + (east ? 1 : 0) + (west ? 1 : 0);
		td.SetFlag( TileFlags.THallway, count == 3 );
		td.SetFlag( TileFlags.CrossHallway, count == 4 );
		td.SetFlag( TileFlags.Hallway, true ); // you were setting this in GenerateHallwayWall()

		// OuterEdge: any adjacent tile that has BuildingId == 0
		bool outer =
			(nI >= 0 && board.Data.RefAtIndex( nI ).BuildingId == 0) ||
			(sI >= 0 && board.Data.RefAtIndex( sI ).BuildingId == 0) ||
			(eI >= 0 && board.Data.RefAtIndex( eI ).BuildingId == 0) ||
			(wI >= 0 && board.Data.RefAtIndex( wI ).BuildingId == 0);

		td.SetFlag( TileFlags.OuterEdge, outer );
	}

	// -------- Convenience: world <-> index ---------------------------------------------

	/// Convert a world position to an index (returns false if out of bounds).
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static bool TryWorldToIndex( Board board, in Vector3 worldPos, out int index )
		=> board.TryWorldToIndex( worldPos, out index ); // delegate to your Board method
}

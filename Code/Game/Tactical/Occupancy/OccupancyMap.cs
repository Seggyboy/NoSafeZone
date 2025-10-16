using System;
using System.Runtime.CompilerServices;
using Sandbox;

public sealed class OccupancyMap : Component
{
	// Dimensions are optional but handy if you ever want (x,y,z) helpers later.
	[Property] Board Board;
	public int Width, Length, Height;

	/// <summary>UnitId at each tile index. -1 = empty.</summary>
	public int[] UnitIdAt;

	/// <summary>Reservation owner for each tile index. -1 = none.</summary>
	public int[] ReservedBy;

	/// <summary>Bump anytime occupancy or reservations change; consumers can use this to invalidate caches.</summary>
	public int Version { get; private set; }

   
	public void Initialize()
	{
		Log.Info( "OccupancyMap: Initializing..." );	
		if(Board == null)
		{
			Log.Info( "OccupancyMap: Board not set" );
			return;
		}
		Width = Board.Width; Length = Board.Length; Height = Math.Max( 1, Board.Height );
		int size = Width * Length * Height;


			UnitIdAt = new int[size];

			ReservedBy = new int[size];

		Array.Fill( UnitIdAt, -1 );
		Array.Fill( ReservedBy, -1 );
		Version++;
	}

	/// <summary>Re-init when you already know the flat size; useful during early refactor.</summary>
	public void Initialize( int size )
	{
		if ( UnitIdAt == null || UnitIdAt.Length != size )
			UnitIdAt = new int[size];
		if ( ReservedBy == null || ReservedBy.Length != size )
			ReservedBy = new int[size];
		Array.Fill( UnitIdAt, -1 );
		Array.Fill( ReservedBy, -1 );
		Version++;
	}

	// -------- Fast queries --------

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool IsOccupied( int index ) => UnitIdAt != null && UnitIdAt[index] >= 0;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public int Get( int index ) => UnitIdAt[index];

	public bool TryGet(int index, out int unitId)
	{
		unitId = -1;
		if ( UnitIdAt == null || index < 0 || index >= UnitIdAt.Length ) return false;
		unitId = UnitIdAt[index];
		return true;
	}

	/// <summary>True if occupied by someone else, or (optionally) reserved by someone else.</summary>
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool IsBlocked( int index, int moverUnitId = -1, bool honorReservations = true )
	{
		int occ = UnitIdAt[index];
		if ( occ >= 0 && occ != moverUnitId ) return true;
		if ( !honorReservations ) return false;
		int res = ReservedBy[index];
		return res >= 0 && res != moverUnitId;
	}

	// -------- Mutations (claim / release / move) --------

	/// <summary>Claim an empty tile for unitId. Returns false if already occupied.</summary>
	public bool TryClaim( int index, int unitId )
	{
		if ( UnitIdAt[index] >= 0  ) return false;
		UnitIdAt[index] = unitId;
		Version++;
		return true;
	}

	/// <summary>Release a tile only if it is currently held by unitId.</summary>
	public bool Release( int index, int unitId )
	{
		if ( UnitIdAt[index] != unitId ) return false;
		UnitIdAt[index] = -1;
		Version++;
		return true;
	}

	/// <summary>Force-clear a tile occupancy (use sparingly; ignores current owner).</summary>
	public void ForceClear( int index )
	{
		if ( UnitIdAt[index] != -1 )
		{
			UnitIdAt[index] = -1;
			Version++;
		}
	}

	/// <summary>Move unitId from one tile to another if the target isn’t blocked (optionally honoring reservations).</summary>
	public bool TryMove( int fromIndex, int toIndex, int unitId, bool honorReservations = true )
	{
		// Validate ownership of 'from'
		if ( UnitIdAt[fromIndex] != unitId ) return false;

		// Check block at 'to'
		if ( IsBlocked( toIndex, unitId, honorReservations ) ) return false;

		UnitIdAt[fromIndex] = -1;
		UnitIdAt[toIndex] = unitId;
		Version++;
		return true;
	}

	// -------- Reservations (for path planning) --------

	/// <summary>Reserve a sequence of tiles for unitId (e.g., a path). Overwrites previous reservations by the same unit.</summary>
	public void ReservePath( ReadOnlySpan<int> indices, int unitId )
	{
		for ( int i = 0; i < indices.Length; i++ )
			ReservedBy[indices[i]] = unitId;
		Version++;
	}

	/// <summary>Clear all reservations owned by this unit. (O(N); for O(k) keep a per-unit list.)</summary>
	public void ClearReservations( int unitId )
	{
		if ( ReservedBy == null ) return;
		for ( int i = 0; i < ReservedBy.Length; i++ )
			if ( ReservedBy[i] == unitId ) ReservedBy[i] = -1;
		Version++;
	}

	/// <summary>Clear ALL reservations.</summary>
	public void ClearAllReservations()
	{
		if ( ReservedBy == null ) return;
		Array.Fill( ReservedBy, -1 );
		Version++;
	}

	// -------- Bulk ops --------

	public void ClearAllOccupancy()
	{
		if ( UnitIdAt == null ) return;
		Array.Fill( UnitIdAt, -1 );
		Version++;
	}

	public void ClearTile( int index )
	{
		if ( UnitIdAt == null ) return;
		if ( UnitIdAt[index] != -1 ) { UnitIdAt[index] = -1; Version++; }
		if ( ReservedBy != null && ReservedBy[index] != -1 ) { ReservedBy[index] = -1; Version++; }
	}

	// Optional helpers if you also keep dimensions set:
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public int Index( int x, int y, int z = 0 ) => x + y * Width + z * (Width * Length);

	// ---------- Footprints (vehicles / big units) ----------

	public enum FootprintPivot { MinCorner, Center }

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool InBoundsXY( int x, int y ) => (uint)x < (uint)Width && (uint)y < (uint)Length;

	/// True if the WxL rectangle at (minX,minY,z) is fully inside the board and not blocked
	/// by other units (and, optionally, other reservations).
	public bool CanClaimFootprint( int minX, int minY, int z, int w, int l, int unitId, bool honorReservations = true )
	{
		if ( w <= 0 || l <= 0 ) return false;
		if ( Board == null ) return false;

		// Bounds check upfront (fast)
		if ( minX < 0 || minY < 0 || minX + w > Width || minY + l > Length ) return false;

		int stride = Width * Length;
		int zBase = z * stride;

		for ( int y = minY; y < minY + l; y++ )
		{
			int rowBase = zBase + y * Width + minX;
			for ( int x = 0; x < w; x++ )
			{
				int idx = rowBase + x;

				// Occupancy / reservation gate
				int occ = UnitIdAt[idx];
				if ( occ >= 0 && occ != unitId ) return false;

				if ( honorReservations )
				{
					int res = ReservedBy[idx];
					if ( res >= 0 && res != unitId ) return false;
				}
			}
		}
		return true;
	}

	/// Claim the entire WxL rectangle at (minX,minY,z). Succeeds only if *all* cells are free.
	/// Returns false and makes no changes if any cell is blocked or out of bounds.
	public bool TryClaimFootprint( int minX, int minY, int z, int w, int l, int unitId, bool honorReservations = true )
	{
		if ( !CanClaimFootprint( minX, minY, z, w, l, unitId, honorReservations ) )
			return false;

		int stride = Width * Length;
		int zBase = z * stride;

		for ( int y = minY; y < minY + l; y++ )
		{
			int rowBase = zBase + y * Width + minX;
			for ( int x = 0; x < w; x++ )
			{
				int idx = rowBase + x;
				UnitIdAt[idx] = unitId;
			}
		}
		Version++;
		return true;
	}

	/// Release tiles in the WxL rectangle that are currently owned by unitId (ignores others).
	public void ReleaseFootprint( int minX, int minY, int z, int w, int l, int unitId )
	{
		if ( w <= 0 || l <= 0 ) return;
		if ( minX < 0 || minY < 0 || minX >= Width || minY >= Length ) return; // quick reject
		int maxX = Math.Min( Width, minX + w );
		int maxY = Math.Min( Length, minY + l );

		int stride = Width * Length;
		int zBase = z * stride;

		bool changed = false;
		for ( int y = minY; y < maxY; y++ )
		{
			int rowBase = zBase + y * Width + minX;
			for ( int x = minX; x < maxX; x++ )
			{
				int idx = zBase + y * Width + x;
				if ( UnitIdAt[idx] == unitId ) { UnitIdAt[idx] = -1; changed = true; }
			}
		}
		if ( changed ) Version++;
	}

	/// Reserve a WxL footprint for path planning (does not change occupancy).
	public void ReserveFootprint( int minX, int minY, int z, int w, int l, int unitId )
	{
		if ( w <= 0 || l <= 0 ) return;
		if ( minX < 0 || minY < 0 || minX + w > Width || minY + l > Length ) return;

		int stride = Width * Length;
		int zBase = z * stride;

		for ( int y = minY; y < minY + l; y++ )
		{
			int rowBase = zBase + y * Width + minX;
			for ( int x = 0; x < w; x++ )
				ReservedBy[rowBase + x] = unitId;
		}
		Version++;
	}

	/// Clear reservations in the WxL footprint if they belong to unitId.
	public void ClearFootprintReservations( int minX, int minY, int z, int w, int l, int unitId )
	{
		if ( w <= 0 || l <= 0 ) return;
		if ( minX < 0 || minY < 0 || minX + w > Width || minY + l > Length ) return;

		int stride = Width * Length;
		int zBase = z * stride;

		bool changed = false;
		for ( int y = minY; y < minY + l; y++ )
		{
			int rowBase = zBase + y * Width + minX;
			for ( int x = 0; x < w; x++ )
			{
				int i = rowBase + x;
				if ( ReservedBy[i] == unitId ) { ReservedBy[i] = -1; changed = true; }
			}
		}
		if ( changed ) Version++;
	}

	/// Convenience: center-anchored footprint (rounds down for even sizes).
	public bool TryClaimFootprintCentered( int centerIndex, int w, int l, int unitId, int zOverride = -1, bool honorReservations = true )
	{
		if ( Board == null ) return false;
		Board.FromIndex( centerIndex, out int cx, out int cy, out int cz );
		int z = (zOverride >= 0) ? zOverride : cz;

		// Convert center to min corner (floor for even sizes)
		int minX = cx - (w >> 1);
		int minY = cy - (l >> 1);
		return TryClaimFootprint( minX, minY, z, w, l, unitId, honorReservations );
	}

	/// Convenience: corner-anchored by index (uses that index as min corner).
	public bool TryClaimFootprintAtIndex( int minCornerIndex, int w, int l, int unitId, bool honorReservations = true )
	{
		if ( Board == null ) return false;
		Board.FromIndex( minCornerIndex, out int x, out int y, out int z );
		return TryClaimFootprint( x, y, z, w, l, unitId, honorReservations );
	}

	/// Try to move a footprint from (fromMinX,fromMinY) to (toMinX,toMinY) on the same Z.
	/// Succeeds only if the destination rectangle is free (ignoring cells already owned by unitId).
	public bool TryMoveFootprint( int fromMinX, int fromMinY, int toMinX, int toMinY, int z, int w, int l, int unitId, bool honorReservations = true )
	{
		// Quick accept if no movement
		if ( fromMinX == toMinX && fromMinY == toMinY ) return true;

		// Check destination (allow overlap with current footprint)
		if ( !IsFootprintMoveFree( fromMinX, fromMinY, toMinX, toMinY, z, w, l, unitId, honorReservations ) )
			return false;

		// Release old cells, claim new cells
		ReleaseFootprint( fromMinX, fromMinY, z, w, l, unitId );
		TryClaimFootprint( toMinX, toMinY, z, w, l, unitId, honorReservations );
		return true;
	}

	/// Internal: destination free test that ignores overlap with the unit's current footprint.
	private bool IsFootprintMoveFree( int fromX, int fromY, int toX, int toY, int z, int w, int l, int unitId, bool honorReservations )
	{
		// Bounds
		if ( toX < 0 || toY < 0 || toX + w > Width || toY + l > Length ) return false;

		int stride = Width * Length;
		int zBase = z * stride;

		for ( int y = toY; y < toY + l; y++ )
		{
			for ( int x = toX; x < toX + w; x++ )
			{
				// If the destination cell is part of the current footprint, ignore
				bool overlaps =
					(x >= fromX && x < fromX + w) &&
					(y >= fromY && y < fromY + l);

				if ( overlaps ) continue;

				int idx = zBase + y * Width + x;
				int occ = UnitIdAt[idx];
				if ( occ >= 0 && occ != unitId ) return false;

				if ( honorReservations )
				{
					int res = ReservedBy[idx];
					if ( res >= 0 && res != unitId ) return false;
				}
			}
		}
		return true;
	}

	/// <summary>
	/// True if every tile in the sx×sy footprint centered on centerIndex is not
	/// occupied by someone else and (optionally) not reserved by someone else.
	/// Uses the same centering convention as your vehicle code: half = (size-1)/2.
	/// </summary>
	public bool IsFootprintFreeCentered( int centerIndex, int sx, int sy, int selfUnitId = -1, bool honorReservations = true )
	{
		if ( Board == null || UnitIdAt == null ) return false;
		if ( centerIndex < 0 || centerIndex >= UnitIdAt.Length ) return false;

		Board.FromIndex( centerIndex, out int cx, out int cy, out int cz );

		int halfX = (sx - 1) / 2;
		int halfY = (sy - 1) / 2;

		int minX = cx - halfX;
		int minY = cy - halfY;
		int maxX = minX + sx - 1;
		int maxY = minY + sy - 1;

		// Bounds check up front (fast reject)
		if ( minX < 0 || minY < 0 || maxX >= Board.Width || maxY >= Board.Length )
			return false;

		// Check each tile in the footprint
		for ( int y = minY; y <= maxY; y++ )
			for ( int x = minX; x <= maxX; x++ )
			{
				int idx = Board.Index( x, y, cz );
				if ( IsBlocked( idx, selfUnitId, honorReservations ) )
					return false;
			}

		return true;
	}

	/// <summary>
	/// Claims every tile of the sx×sy footprint centered on centerIndex for unitId.
	/// Returns false if any tile is blocked. On success, Version++.
	/// </summary>
	public bool TryClaimFootprintCentered( int centerIndex, int sx, int sy, int unitId, bool honorReservations = true )
	{
		if ( !IsFootprintFreeCentered( centerIndex, sx, sy, unitId, honorReservations ) )
			return false;

		Board.FromIndex( centerIndex, out int cx, out int cy, out int cz );

		int halfX = (sx - 1) / 2;
		int halfY = (sy - 1) / 2;

		int minX = cx - halfX;
		int minY = cy - halfY;
		int maxX = minX + sx - 1;
		int maxY = minY + sy - 1;

		for ( int y = minY; y <= maxY; y++ )
			for ( int x = minX; x <= maxX; x++ )
			{
				int idx = Board.Index( x, y, cz );
				UnitIdAt[idx] = unitId;
				// optional: clear our own reservations as we occupy
				if ( ReservedBy != null && ReservedBy[idx] == unitId )
					ReservedBy[idx] = -1;
			}

		Version++;
		return true;
	}

	/// <summary>
	/// Releases any tiles in the sx×sy footprint centered on centerIndex that are
	/// currently owned by unitId (leaves other units untouched). Version++ if any change.
	/// </summary>
	public void ReleaseFootprintCentered( int centerIndex, int sx, int sy, int unitId )
	{
		if ( Board == null || UnitIdAt == null ) return;
		if ( centerIndex < 0 || centerIndex >= UnitIdAt.Length ) return;

		Board.FromIndex( centerIndex, out int cx, out int cy, out int cz );

		int halfX = (sx - 1) / 2;
		int halfY = (sy - 1) / 2;

		int minX = cx - halfX;
		int minY = cy - halfY;
		int maxX = minX + sx - 1;
		int maxY = minY + sy - 1;

		bool changed = false;

		// Clamp to board just in case caller passes edge cases
		minX = Math.Max( 0, minX );
		minY = Math.Max( 0, minY );
		maxX = Math.Min( Board.Width - 1, maxX );
		maxY = Math.Min( Board.Length - 1, maxY );

		for ( int y = minY; y <= maxY; y++ )
			for ( int x = minX; x <= maxX; x++ )
			{
				int idx = Board.Index( x, y, cz );
				if ( UnitIdAt[idx] == unitId )
				{
					UnitIdAt[idx] = -1;
					changed = true;
				}
				// optional: clear our reservations inside the released area
				if ( ReservedBy != null && ReservedBy[idx] == unitId )
				{
					ReservedBy[idx] = -1;
					changed = true;
				}
			}

		if ( changed ) Version++;
	}

	/// True if index is adjacent (4-neigh) to the sx×sy footprint centered on centerIndex.
	/// Corners are NOT considered adjacent. Works for odd or even sizes.
	public bool IsIndexAdjacentToFootprintCentered( int index, int centerIndex, int sx, int sy )
	{
		if ( Board == null || UnitIdAt == null ) return false;
		if ( index < 0 || index >= UnitIdAt.Length ) return false;
		if ( centerIndex < 0 || centerIndex >= UnitIdAt.Length ) return false;

		Board.FromIndex( centerIndex, out int cx, out int cy, out int cz );
		Board.FromIndex( index, out int ix, out int iy, out int iz );
		if ( iz != cz ) return false; // must be same layer

		int halfX = (sx - 1) / 2;
		int halfY = (sy - 1) / 2;

		int minX = cx - halfX;
		int minY = cy - halfY;
		int maxX = minX + sx - 1;
		int maxY = minY + sy - 1;

		// If inside the footprint, it's not adjacent
		if ( ix >= minX && ix <= maxX && iy >= minY && iy <= maxY )
			return false;

		// On north/south edges just outside (no corners)
		bool onNorth = (iy == minY - 1) && (ix >= minX && ix <= maxX);
		bool onSouth = (iy == maxY + 1) && (ix >= minX && ix <= maxX);

		// On west/east edges just outside (no corners)
		bool onWest = (ix == minX - 1) && (iy >= minY && iy <= maxY);
		bool onEast = (ix == maxX + 1) && (iy >= minY && iy <= maxY);

		return onNorth || onSouth || onWest || onEast;
	}

	/// Enumerate the perimeter indices (the 4-neigh “ring” around the footprint, no corners).
	public IEnumerable<int> EnumerateFootprintPerimeterCentered( int centerIndex, int sx, int sy )
	{
		if ( Board == null ) yield break;

		Board.FromIndex( centerIndex, out int cx, out int cy, out int cz );
		int halfX = (sx - 1) / 2;
		int halfY = (sy - 1) / 2;

		int minX = cx - halfX;
		int minY = cy - halfY;
		int maxX = minX + sx - 1;
		int maxY = minY + sy - 1;

		// North & South (skip corners)
		for ( int x = Math.Max( minX, 0 ); x <= Math.Min( maxX, Board.Width - 1 ); x++ )
		{
			int ny = minY - 1;
			if ( ny >= 0 ) yield return Board.Index( x, ny, cz );

			int syy = maxY + 1;
			if ( syy < Board.Length ) yield return Board.Index( x, syy, cz );
		}

		// West & East (skip corners)
		for ( int y = Math.Max( minY, 0 ); y <= Math.Min( maxY, Board.Length - 1 ); y++ )
		{
			int wx = minX - 1;
			if ( wx >= 0 ) yield return Board.Index( wx, y, cz );

			int ex = maxX + 1;
			if ( ex < Board.Width ) yield return Board.Index( ex, y, cz );
		}
	}

}

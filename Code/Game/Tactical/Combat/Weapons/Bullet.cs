using System;
using Sandbox;

public sealed class Bullet : Component
{
	[Property] public Board Board { get; set; }
	[Property] public OccupancyMap Occupancy { get; set; }

	[Property] public Vector3 StartPos { get; set; }
	[Property] public Vector3 EndPos { get; set; }
	[Property] public float Speed { get; set; } = 3000f;

	// Who fired (so we don't hit the shooter)
	[Property] public int ShooterId { get; set; } = -1;

	// Optional: apply damage on impact here (or do it in Weapon/Bullet.OnHit externally)
	[Property] public int Damage { get; set; } = 35;

	private float _totalDist;
	private float _traveled;

	private int _startIdx = -1;
	private int _prevIdx = -1;
	private int _currIdx = -1;

	private Vector3 _prevPos;

	// Tile flags that should stop a bullet if the projectile fully enters the tile
	const TileFlags BulletBlockers = TileFlags.Wall | TileFlags.FullCover | TileFlags.BlocksVision;

	protected override void OnStart()
	{
		_totalDist = (EndPos - StartPos).Length;
		_prevPos = StartPos;

		if ( Board == null || Board.Data == null )
		{
			Log.Warning( "[Bullet] Missing Board." );
			GameObject.Destroy();
			return;
		}

		if ( !Board.TryWorldToIndex( StartPos, out _startIdx ) )
		{
			Log.Warning( "[Bullet] Start outside board." );
			GameObject.Destroy();
			return;
		}

		Occupancy ??= Scene.GetAllComponents<OccupancyMap>().FirstOrDefault();
	}

	protected override void OnUpdate()
	{
		if ( _totalDist <= 0f ) { GameObject.Destroy(); return; }

		// advance
		float step = Speed * Time.Delta;
		_traveled += step;

		float t = Math.Clamp( _traveled / _totalDist, 0f, 1f );
		Vector3 newPos = Vector3.Lerp( StartPos, EndPos, t );

		// update tile index at new position
		_prevIdx = _currIdx;
		Board.TryWorldToIndex( newPos, out _currIdx );

		// 1) crossed into a new tile? check the exact grid edge(s) we crossed
		if ( _prevIdx >= 0 && _currIdx >= 0 && _currIdx != _prevIdx )
		{
			if ( TryEdgeImpact( Board.Data, _prevIdx, _currIdx, _prevPos, newPos, out var impactPos, out var stopIdx ) )
			{
				GameObject.WorldPosition = impactPos;
				DoTileImpact( stopIdx );
				GameObject.Destroy();
				return;
			}
		}

		// move visual after the edge test so we can clamp to impact
		GameObject.WorldPosition = newPos;

		// 2) unit hit (treat occupied tile as a hit)
		if ( _currIdx >= 0 && _currIdx != _startIdx && Occupancy != null )
		{
			int occ = Occupancy.Get( _currIdx ); // -1 if empty
			if ( occ >= 0 && occ != ShooterId )
			{
				DoUnitImpact( _currIdx, occ );
				GameObject.Destroy();
				return;
			}
		}

		// 3) tile volume blocks bullets (e.g., solid voxel)
		if ( _currIdx >= 0 && _currIdx != _startIdx )
		{
			ref readonly TileData td = ref Board.Data.RefAtIndex( _currIdx );
			if ( (td.Flags & BulletBlockers) != 0 && !td.HasFlag( TileFlags.Door ) )
			{
				DoTileImpact( _currIdx );
				GameObject.Destroy();
				return;
			}
		}

		// 4) finished flight
		if ( t >= 1f )
		{
			OnMiss();
			GameObject.Destroy();
			return;
		}

		_prevPos = newPos;
	}

	// -------------------------------------------------------
	// Edge impact with proper diagonal handling:
	// compute intersection with BOTH the vertical and horizontal
	// grid lines we crossed this tick and pick the earlier one.
	// -------------------------------------------------------
	private static bool TryEdgeImpact(
		BoardData bd, int fromIdx, int toIdx,
		Vector3 prevPos, Vector3 newPos,
		out Vector3 hitPos, out int stopIndex )
	{
		hitPos = newPos;
		stopIndex = toIdx;

		ref readonly TileData from = ref bd.RefAtIndex( fromIdx );
		ref readonly TileData to = ref bd.RefAtIndex( toIdx );

		// doors on either side let the shot pass
		if ( from.HasFlag( TileFlags.Door ) || to.HasFlag( TileFlags.Door ) )
			return false;

		bd.FromIndex( fromIdx, out int fx, out int fy, out int fz );
		bd.FromIndex( toIdx, out int tx, out int ty, out int tz );

		int stepX = Math.Clamp( tx - fx, -1, 1 );
		int stepY = Math.Clamp( ty - fy, -1, 1 );

		bool crossedX = stepX != 0;
		bool crossedY = stepY != 0;

		bool blockX =
			(stepX == 1 && (to.HasFlag( TileFlags.WestWall ) || from.HasFlag( TileFlags.EastWall ))) ||
			(stepX == -1 && (to.HasFlag( TileFlags.EastWall ) || from.HasFlag( TileFlags.WestWall )));

		bool blockY =
			(stepY == 1 && (to.HasFlag( TileFlags.SouthWall ) || from.HasFlag( TileFlags.NorthWall ))) ||
			(stepY == -1 && (to.HasFlag( TileFlags.NorthWall ) || from.HasFlag( TileFlags.SouthWall )));

		if ( (!crossedX || !blockX) && (!crossedY || !blockY) )
			return false;

		float ts = GameConstants.Map.TILESIZE;
		Vector3 dir = newPos - prevPos;

		// Compute t for each crossed+blocked edge
		bool haveTX = false, haveTY = false;
		float tX = float.PositiveInfinity, tY = float.PositiveInfinity;

		if ( crossedX && blockX )
		{
			float boundaryX = (stepX > 0 ? (fx + 1) : fx) * ts;
			float denom = Math.Abs( dir.x ) < 1e-6f ? 1e-6f : dir.x;
			tX = (boundaryX - prevPos.x) / denom;
			haveTX = tX >= 0f && tX <= 1f;
		}

		if ( crossedY && blockY )
		{
			float boundaryY = (stepY > 0 ? (fy + 1) : fy) * ts;
			float denom = Math.Abs( dir.y ) < 1e-6f ? 1e-6f : dir.y;
			tY = (boundaryY - prevPos.y) / denom;
			haveTY = tY >= 0f && tY <= 1f;
		}

		// pick the earliest valid edge we actually intersected this step
		if ( haveTX && (!haveTY || tX <= tY) )
		{
			hitPos = prevPos + dir * Math.Clamp( tX, 0f, 1f );
			// stop on the tile BEFORE crossing that vertical boundary
			stopIndex = (stepX > 0) ? fromIdx : toIdx; // from → to: if moving +X, impact belongs to 'from' side
			return true;
		}
		if ( haveTY )
		{
			hitPos = prevPos + dir * Math.Clamp( tY, 0f, 1f );
			// stop on the tile BEFORE crossing that horizontal boundary
			stopIndex = (stepY > 0) ? fromIdx : toIdx;
			return true;
		}

		return false;
	}

	// ---- impacts ----
	private void DoTileImpact( int tileIndex )
	{
		// TODO: decals/sparks/sounds based on flags
		ref readonly TileData td = ref Board.Data.RefAtIndex( tileIndex );
		OnHitTile( tileIndex, td );
	}

	private void DoUnitImpact( int tileIndex, int occupantId )
	{
		// Optional direct damage here
		var target = FindCharacterByUnitId( occupantId );
		target?.Hurt( Damage );
		OnHitUnit( tileIndex, occupantId );
	}

	// ---- overridables / hooks ----
	private void OnHitTile( int tileIndex, in TileData td ) { /* effects */ }
	private void OnHitUnit( int tileIndex, int occupantId ) { /* effects */ }
	private void OnMiss() { /* whiff fx */ }

	// Simple lookup helper (replace with your UnitRegistry if available)
	private Character FindCharacterByUnitId( int unitId )
	{
		foreach ( var c in Scene.GetAllComponents<Character>() )
			if ( c.UnitId == unitId ) return c;
		return null;
	}
}

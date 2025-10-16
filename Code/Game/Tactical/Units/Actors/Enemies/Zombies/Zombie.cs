using Sandbox;
using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Collections.Generic;

public sealed class Zombie : Character
{
	// ---------- Supporting refs ----------
	[Group( "Supporting Components" )][Property] public FlowFields FlowMgr { get; set; }
	[Group( "Supporting Components" )][Property] public OpposingUnits OpposingUnits { get; set; }

	// ---------- Costs / combat ----------
	[Group( "Combat Values" )][Property] public int CostPerAttack = 4;
	[Group( "Combat Values" )][Property] public int CostPerMove = 2;
	[Group( "Combat Values" )][Property] public int MeleeDamage = 15;
	[Group( "Combat Values" )][Property] public bool Mobile = true;

	// ---------- Turn loop ----------
	[Property] public bool IsTakingTurn = false;
	[Property] public float TickDelay = 0.15f;
	private float _tickAcc;

	// ---------- Vision ----------
	[Property] public float LOSCooldown = 0.05f;
	private TimeSince _sinceLos = 999f;

	// ---------- Audio sensing ----------
	[Property] public float AudioSenseCooldown = 0.12f;
	[Property] public float AudioMinThreshold = 2.5f;
	[Property] public int AudioProbeRadius = 6;
	[Property] public float HeardMemoryTime = 4.0f;

	private TimeSince _sinceAudio = 999f;
	private TimeSince _sinceHeard = 999f;
	private int _lastHeardIndex = -1;

	// ---------- Flowfield sampling ----------
	[Property] public float FlowSampleCooldown = 0.07f;
	private float _nextFlowAt;

	// ---------- State ----------
	public enum ZombieUnitState { Idle, Chasing, Attacking, Hunting }
	[Property] public ZombieUnitState State = ZombieUnitState.Idle;

	[Property] public Character TargetChar;
	[Property] public float TargetDistance;

	private int _moveAttempts;

	protected override void OnEnabled()
	{
		base.OnEnabled();

		Team = UnitTeam.AI;
		Weapon = null;         // melee
		Panic = 0;
		CostPerTile = CostPerMove;

		FlowMgr ??= Scene.GetAllComponents<FlowFields>().FirstOrDefault();
		OpposingUnits ??= Scene.GetAllComponents<OpposingUnits>().FirstOrDefault();

		if ( Forward.LengthSquared <= 1e-4f )
			Forward = GameObject.WorldRotation.Forward.WithZ( 0f ).Normal;
	}

	protected override void OnFixedUpdate()
	{
		FlowMgr ??= Scene.GetAllComponents<FlowFields>().FirstOrDefault();
		OpposingUnits ??= Scene.GetAllComponents<OpposingUnits>().FirstOrDefault();

		if ( !IsTakingTurn ) return;

		_tickAcc += Time.Delta;
		if ( _tickAcc < TickDelay ) return;
		_tickAcc = 0f;

		if ( TimeUnits <= 0 || (BattleMaster.Instance?.PlayerUnitsList?.Count ?? 0) == 0 )
		{
			IsTakingTurn = false;
			OpposingUnits?.NotifyZombieFinished( this );
			return;
		}

		RunStateMachine();
	}

	// ============================================================
	// State Machine
	// ============================================================
	private void RunStateMachine()
	{
		switch ( State )
		{
			case ZombieUnitState.Idle:
				{
					if ( TimeUnits < CostPerAttack )
					{
						DeductTUs( TimeUnits ); // end turn.
					}

					if ( IsAdjacentToTarget() && !IsMoving && TimeUnits >= CostPerAttack )
					{
						State = ZombieUnitState.Attacking;
						return;
					}

					if ( CanSeeTarget() )
					{
						State = ZombieUnitState.Chasing;
						return;
					}

					if ( TryAudioHunt() ) { State = ZombieUnitState.Hunting; return; }

					DeductTUs( Math.Min( TimeUnits, 1 ) );
					return;
				}

			case ZombieUnitState.Chasing:
				{

					if ( TimeUnits < CostPerAttack )
					{
						DeductTUs( TimeUnits ); // end turn.
					}
					if ( IsAdjacentToTarget() && !IsMoving && TimeUnits >= CostPerAttack )
					{
						State = ZombieUnitState.Attacking;
						return;
					}

					bool canSee = CanSeeTarget(); // throttled

					if ( Mobile && canSee )
					{
						if ( !IsMoving && TimeUnits >= CostPerMove )
						{
							if ( !MoveAlongFlowfield( TargetChar ) )
							{
								if ( ++_moveAttempts > 20 )
								{
									_moveAttempts = 0;
									DeductTUs( Math.Min( TimeUnits, CostPerMove ) );
									State = ZombieUnitState.Idle;
									return;
								}
							}
							else
							{
								_moveAttempts = 0;
							}
						}
					}
					else
					{
						

						if ( TryAudioHunt() ) { State = ZombieUnitState.Hunting; return; }
						State = ZombieUnitState.Idle;
						return;
					}
					return;
				}

			case ZombieUnitState.Attacking:
				{
					if ( IsMoving || Turning ) return;

					if ( TargetChar == null || TargetChar.Health <= 0 || TimeUnits < CostPerAttack || !IsAdjacentToTarget() )
					{
						State = ZombieUnitState.Idle;
						return;
					}

					Attack( TargetChar );
					return;
				}

			case ZombieUnitState.Hunting:
				{
					if ( !IsMoving && TimeUnits >= CostPerMove )
					{
						if ( !StepTowardAudioPeak() )
						{
							DeductTUs( TimeUnits );
							State = ZombieUnitState.Idle;
							return;
						}
					}
					if ( CanSeeTarget() ) { State = ZombieUnitState.Chasing; return; }

					if ( _sinceHeard >= HeardMemoryTime )
					{
						State = ZombieUnitState.Idle;
						return;
					}

					
					return;
				}
		}
	}

	// ============================================================
	// Flowfield step (only when !IsMoving)
	// ============================================================
	/// Move one tile using a shared, windowed flow field toward the target.
	public bool MoveAlongFlowfield( Character target )
	{
		if ( FlowMgr == null || target == null || Board == null ) return false;
		if ( IsMoving ) return false;
		if ( TimeUnits < CostPerMove ) return false;
		if ( Time.Now < _nextFlowAt ) return false;
		_nextFlowAt = Time.Now + FlowSampleCooldown;

		int goalIdx = GetGoalIndex( target );
		if ( !Board.IsValidIndex( goalIdx ) || !Board.IsValidIndex( CurrentIndex ) ) return false;

		// Request/read the field for this goal (non-blocking; may return null until baked)
		int stepsHorizon = StepsHorizonFor( TimeUnits, CostPerTile );
		var field = FlowMgr.GetOrRequestField( goalIdx, stepsHorizon );

		int nextIdx = CurrentIndex;

		if ( field != null && field.RoughlyCovers( CurrentIndex, Board ) && field.Reachable( CurrentIndex ) )
		{
			// Prefer flow read (with occupancy-aware lateral fallbacks)
			nextIdx = FlowRead.PickNextIndex( field, Board, Occupancy, CurrentIndex );
		}
		else
		{
			// Field not ready in cache yet — take a greedy step so we don’t stall
			nextIdx = StepGreedyToward( goalIdx );
		}

		if ( nextIdx >= 0 && nextIdx != CurrentIndex )
		{
			var q = GameObject.Components.Get<OrderQueue>();
			if ( q == null )
			{
				q = GameObject.AddComponent<OrderQueue>();
			}
			q.Enqueue( new MoveToOrder( nextIdx ) );
			return true;
		}
		return false;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private static int StepsHorizonFor( int timeUnits, int costPerTile )
	{
		// small lookahead so fields don’t overflood; manager adds padding
		return Math.Max( 8, (int)MathF.Ceiling( (float)timeUnits / Math.Max( 1, costPerTile ) ) + 6 );
	}

	private int GetGoalIndex( Character target )
	{
		// If you have smarter target selection, plug it here.
		// Default: target’s current tile.
		return target.CurrentIndex;
	}

	/// Very small fallback if the field isn’t ready yet: step that reduces octile distance and respects walls/occupancy.
	private int StepGreedyToward( int goalIdx )
	{
		if ( !Board.IsValidIndex( CurrentIndex ) || !Board.IsValidIndex( goalIdx ) ) return CurrentIndex;

		Board.FromIndex( CurrentIndex, out int cx, out int cy, out int cz );
		Board.FromIndex( goalIdx, out int gx, out int gy, out _ );

		ReadOnlySpan<(int dx, int dy)> nbrs = stackalloc (int, int)[] {
			( 1, 0), (-1, 0), (0, 1), (0,-1),
			( 1, 1), (-1, 1), (-1,-1), (1,-1)
		};

		float best = float.PositiveInfinity;
		int bestIdx = CurrentIndex;

		for ( int i = 0; i < nbrs.Length; i++ )
		{
			int nx = cx + nbrs[i].dx, ny = cy + nbrs[i].dy;
			if ( !Board.IsInBounds( nx, ny ) ) continue;

			int nei = Board.Index( nx, ny, cz );
			if ( !CanEnterIndex( CurrentIndex, nei ) ) continue;
			if ( Occupancy != null && Occupancy.IsBlocked( nei ) ) continue;

			float d = OctileDistance( nei, goalIdx );
			// tiny cardinal bias to reduce diagonal jitter
			if ( nbrs[i].dx == 0 || nbrs[i].dy == 0 ) d -= 0.01f;

			if ( d < best ) { best = d; bestIdx = nei; }
		}
		return bestIdx;
	}

	// ============================================================
	// Vision (cone + LOS), throttled
	// ============================================================
	private bool CanSeeTarget()
	{
		if ( Board == null || !Board.IsValidIndex( CurrentIndex ) ) return false;

		var players = BattleMaster.Instance?.PlayerUnitsList;
		if ( players == null || players.Count == 0 ) { TargetChar = null; return false; }

		if ( _sinceLos < LOSCooldown ) return TargetChar != null;

		_sinceLos = 0;

		int radius = VisionRadius;
		float cosHalf = MathF.Cos( MathX.DegreeToRadian( FOV * 0.5f ) );

		Vector2 origin = IndexToVec2( CurrentIndex );

		var fwd3 = GameObject.WorldRotation.Forward.WithZ( 0f );
		if ( fwd3.LengthSquared < 1e-4f ) fwd3 = Forward;
		Vector2 fwd = new Vector2( fwd3.x, fwd3.y ).Normal;

		Character best = null;
		float bestDist = float.MaxValue;

		foreach ( var go in players )
		{
			var c = go.Components.Get<Character>();
			if ( c == null || c.Health <= 0 || !Board.IsValidIndex( c.CurrentIndex ) ) continue;

			float dTiles = OctileDistance( CurrentIndex, c.CurrentIndex );
			if ( dTiles > radius ) continue;

			Vector2 to = (IndexToVec2( c.CurrentIndex ) - origin).Normal;
			if ( Vector2.Dot( fwd, to ) < cosHalf ) continue;

			if ( !HasLOS( CurrentIndex, c.CurrentIndex ) ) continue;

			if ( dTiles < bestDist ) { bestDist = dTiles; best = c; }
		}

		TargetChar = best;
		TargetDistance = best != null ? bestDist : 0f;
		return best != null;
	}

	private bool HasLOS( int fromIdx, int toIdx )
	{
		if ( Board == null || !Board.IsValidIndex( fromIdx ) || !Board.IsValidIndex( toIdx ) ) return false;

		Board.FromIndex( fromIdx, out int x0, out int y0, out int z );
		Board.FromIndex( toIdx, out int x1, out int y1, out _ );

		int dx = Math.Abs( x1 - x0 ), sx = x0 < x1 ? 1 : -1;
		int dy = -Math.Abs( y1 - y0 ), sy = y0 < y1 ? 1 : -1;
		int err = dx + dy;

		int x = x0, y = y0;
		while ( true )
		{
			if ( x == x1 && y == y1 ) return true;

			int e2 = 2 * err;
			int nx = x, ny = y;
			if ( e2 >= dy ) { err += dy; nx += sx; }
			if ( e2 <= dx ) { err += dx; ny += sy; }

			int aIdx = Board.Index( x, y, z );
			int bIdx = Board.Index( nx, ny, z );
			if ( !EdgeOpenForVision( aIdx, bIdx ) ) return false;

			x = nx; y = ny;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool EdgeOpenForVision( int aIdx, int bIdx )
	{
		ref readonly TileData a = ref Board.Data.RefAtIndex( aIdx );
		ref readonly TileData b = ref Board.Data.RefAtIndex( bIdx );

		Board.FromIndex( aIdx, out int ax, out int ay, out _ );
		Board.FromIndex( bIdx, out int bx, out int by, out _ );

		int dx = bx - ax, dy = by - ay;

		if ( Math.Abs( dx ) + Math.Abs( dy ) == 1 )
		{
			bool window = a.HasFlag( TileFlags.Window ) || b.HasFlag( TileFlags.Window );
			if ( dx == 1 ) return !(b.HasFlag( TileFlags.WestWall ) || a.HasFlag( TileFlags.EastWall )) || window;
			if ( dx == -1 ) return !(b.HasFlag( TileFlags.EastWall ) || a.HasFlag( TileFlags.WestWall )) || window;
			if ( dy == 1 ) return !(b.HasFlag( TileFlags.SouthWall ) || a.HasFlag( TileFlags.NorthWall )) || window;
			if ( dy == -1 ) return !(b.HasFlag( TileFlags.NorthWall ) || a.HasFlag( TileFlags.SouthWall )) || window;
		}

		if ( dx != 0 && dy != 0 )
		{
			int sx = Math.Sign( dx ), sy = Math.Sign( dy );
			int midX = Board.Index( ax + sx, ay, 0 );
			int midY = Board.Index( ax, ay + sy, 0 );
			bool viaX = EdgeOpenForVision( aIdx, midX ) && EdgeOpenForVision( midX, bIdx );
			bool viaY = EdgeOpenForVision( aIdx, midY ) && EdgeOpenForVision( midY, bIdx );
			return viaX || viaY;
		}

		return true;
	}

	// ============================================================
	// Audio hunting (unchanged)
	// ============================================================
	private bool TryAudioHunt()
	{
		if ( AudioMap == null || Board == null || !Board.IsValidIndex( CurrentIndex ) ) return false;

		bool hasRecent = _lastHeardIndex >= 0 && _sinceHeard < HeardMemoryTime;

		if ( _sinceAudio >= AudioSenseCooldown || !hasRecent )
		{
			_sinceAudio = 0;
			if ( SenseAudioLoudest( out var loudIdx, out var loudVal ) )
			{
				_lastHeardIndex = loudIdx;
				_sinceHeard = 0;
				hasRecent = true;
			}
		}

		return hasRecent;
	}

	private bool SenseAudioLoudest( out int loudestIdx, out float loudVal )
	{
		loudestIdx = -1; loudVal = 0f;

		Board.FromIndex( CurrentIndex, out int cx, out int cy, out int cz );

		int W = AudioMap.Width, L = AudioMap.Length;
		int minX = Math.Max( 0, cx - AudioProbeRadius );
		int maxX = Math.Min( W - 1, cx + AudioProbeRadius );
		int minY = Math.Max( 0, cy - AudioProbeRadius );
		int maxY = Math.Min( L - 1, cy + AudioProbeRadius );

		float best = 0f; int bestIdx = -1;

		for ( int y = minY; y <= maxY; y++ )
			for ( int x = minX; x <= maxX; x++ )
			{
				int ai = GridIndex.Index( x, y, cz, W, L );
				float v = AudioMap.Data[ai];

				if ( v > 0f )
				{
					int idx = Board.Index( x, y, cz );
					if ( !HasLOS( CurrentIndex, idx ) ) v *= 0.6f;
				}

				if ( v > best ) { best = v; bestIdx = Board.Index( x, y, cz ); }
			}

		if ( bestIdx >= 0 && best >= AudioMinThreshold )
		{
			loudestIdx = bestIdx; loudVal = best;
			return true;
		}
		return false;
	}

	private bool StepTowardAudioPeak()
	{
		if ( _lastHeardIndex < 0 ) return false;
		if ( _lastHeardIndex == CurrentIndex ) { _lastHeardIndex = -1; return false; }

		ReadOnlySpan<(int dx, int dy)> nbrs = stackalloc (int, int)[] {
			( 1, 0), (-1, 0), (0, 1), (0,-1),
			( 1, 1), (-1, 1), (-1,-1), (1,-1)
		};

		Board.FromIndex( CurrentIndex, out int cx, out int cy, out int cz );
		int ax, ay, az; Board.FromIndex( _lastHeardIndex, out ax, out ay, out az );

		int best = -1; float bestScore = float.NegativeInfinity;

		for ( int i = 0; i < nbrs.Length; i++ )
		{
			int nx = cx + nbrs[i].dx, ny = cy + nbrs[i].dy;
			if ( !Board.IsInBounds( nx, ny ) ) continue;

			int nei = Board.Index( nx, ny, cz );
			if ( !CanEnterIndex( CurrentIndex, nei ) ) continue;
			if ( Occupancy != null && Occupancy.IsBlocked( nei ) ) continue;

			int ai = GridIndex.Index( nx, ny, cz, AudioMap.Width, AudioMap.Length );
			float heat = AudioMap.Data[ai];

			Vector2 goalDir = new Vector2( ax - cx, ay - cy ).Normal;
			Vector2 stepDir = new Vector2( nbrs[i].dx, nbrs[i].dy ).Normal;
			float align = Vector2.Dot( goalDir, stepDir );

			float score = heat + 0.15f * align;
			if ( score > bestScore ) { bestScore = score; best = nei; }
		}

		if ( best >= 0 )
		{
			var q = GameObject.Components.Get<OrderQueue>();
			if ( q == null )
			{
				q = GameObject.AddComponent<OrderQueue>();
			}
			q.Enqueue( new MoveToOrder( best ) );
			return true;
		}

		_lastHeardIndex = -1;
		return false;
	}

	// ============================================================
	// Combat
	// ============================================================
	private void Attack( Character target )
	{
		if ( target == null || target.Health <= 0 ) return;
		if ( TimeUnits < CostPerAttack ) return;

		FaceIndexAsync( target.CurrentIndex );

		target.IsBeingAttacked = true;
		ModelRenderer?.Set( "attack", true );

		target.Hurt( MeleeDamage );
		DeductTUs( CostPerAttack );

		target.IsBeingAttacked = false;
	}

	// ============================================================
	// Adjacency & movement wall checks
	// ============================================================
	public bool IsAdjacentToTarget()
	{
		if ( TargetChar == null || !Board.IsValidIndex( CurrentIndex ) || !Board.IsValidIndex( TargetChar.CurrentIndex ) )
			return false;

		Board.FromIndex( CurrentIndex, out int ax, out int ay, out _ );
		Board.FromIndex( TargetChar.CurrentIndex, out int bx, out int by, out _ );
		if ( Math.Max( Math.Abs( ax - bx ), Math.Abs( ay - by ) ) > 1 ) return false;

		return CanEnterIndex( CurrentIndex, TargetChar.CurrentIndex );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private static bool IsWalkable( in TileData td )
		=> !td.HasFlag( TileFlags.Hallway );

	private bool CanEnterIndex( int fromIdx, int toIdx )
	{
		ref readonly TileData from = ref Board.Data.RefAtIndex( fromIdx );
		ref readonly TileData to = ref Board.Data.RefAtIndex( toIdx );
		if ( !IsWalkable( from ) || !IsWalkable( to ) ) return false;

		if ( from.HasFlag( TileFlags.Door ) || to.HasFlag( TileFlags.Door ) ) return true;

		Board.FromIndex( fromIdx, out int fx, out int fy, out int fz );
		Board.FromIndex( toIdx, out int tx, out int ty, out int tz );

		int dx = Math.Clamp( tx - fx, -1, 1 );
		int dy = Math.Clamp( ty - fy, -1, 1 );

		if ( dx == 1 && (to.HasFlag( TileFlags.WestWall ) || from.HasFlag( TileFlags.EastWall )) ) return false;
		if ( dx == -1 && (to.HasFlag( TileFlags.EastWall ) || from.HasFlag( TileFlags.WestWall )) ) return false;
		if ( dy == 1 && (to.HasFlag( TileFlags.SouthWall ) || from.HasFlag( TileFlags.NorthWall )) ) return false;
		if ( dy == -1 && (to.HasFlag( TileFlags.NorthWall ) || from.HasFlag( TileFlags.SouthWall )) ) return false;

		if ( dx != 0 && dy != 0 )
		{
			int midX = Board.Index( fx + dx, fy, fz );
			int midY = Board.Index( fx, fy + dy, fz );
			if ( !CanCrossEdge( fromIdx, midX ) ) return false;
			if ( !CanCrossEdge( fromIdx, midY ) ) return false;
		}
		return true;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool CanCrossEdge( int aIdx, int bIdx )
	{
		ref readonly TileData a = ref Board.Data.RefAtIndex( aIdx );
		ref readonly TileData b = ref Board.Data.RefAtIndex( bIdx );
		if ( !IsWalkable( a ) || !IsWalkable( b ) ) return false;
		if ( a.HasFlag( TileFlags.Door ) || b.HasFlag( TileFlags.Door ) ) return true;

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

	// ============================================================
	// Small index utils
	// ============================================================
	private Vector2 IndexToVec2( int idx )
	{
		Board.FromIndex( idx, out int x, out int y, out _ );
		return new Vector2( x, y );
	}

	private float OctileDistance( int aIdx, int bIdx )
	{
		Board.FromIndex( aIdx, out int ax, out int ay, out _ );
		Board.FromIndex( bIdx, out int bx, out int by, out _ );
		int dx = Math.Abs( ax - bx ), dy = Math.Abs( ay - by );
		int mn = Math.Min( dx, dy ), mx = Math.Max( dx, dy );
		const float CARD = 1f, DIAG = 1.41421356f;
		return DIAG * mn + CARD * (mx - mn);
	}
}

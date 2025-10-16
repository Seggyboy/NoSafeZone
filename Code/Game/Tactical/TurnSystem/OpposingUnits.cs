using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

public sealed class OpposingUnits : Component
{
	[Property] private BattleMaster battleMaster { get; set; }
	[Property] private Board Board { get; set; }
	[Property] private BoardVoronoiBaker Voronoi {get; set;}
	[Property] VisibilityScheduler VisibilityScheduler;
	[Property] FlowFields FlowFields;


	[Property] private FogOfWar FogOfWar { get; set; }

	// Optional: who AI currently �knows about�
	[Property] public List<Character> KnownEnemy { get; set; }

	// Stagger brain updates a little so not all zombies tick the same frame
	[Property] public float TickJitterMax { get; set; } = 0.06f;  // seconds added to each zombie's TickDelay
	[Property] public int ZombieTurnTU { get; set; } = 25;     // per-turn TU for each zombie

	
	// Throttled enemy-vision union refresh (AI spotters)
	[Property] public float EnemyVisInterval { get; set; } = 0.10f;
	private TimeSince _sinceEnemy = 999f;

	private bool _aiTurnRunning = false;
	[Property] private List<Zombie> _activeZombies = new();

	protected override void OnEnabled()
	{
		TacticalEvents.StartAITurnEvent += StartTurn;
		KnownEnemy = new List<Character>();
		FogOfWar ??= Scene.GetAllComponents<FogOfWar>().FirstOrDefault();
	}

	protected override void OnDisabled()
	{
		TacticalEvents.StartAITurnEvent -= StartTurn;
		KnownEnemy?.Clear();
		_aiTurnRunning = false;
		_activeZombies?.Clear();
	}

	protected override void OnUpdate()
	{
		if ( !_aiTurnRunning ) return;

		// Throttled �enemy union� visibility pass for AI spotters
		if ( _sinceEnemy >= EnemyVisInterval )
		{
			_sinceEnemy = 0;
			//RefreshEnemyVisOnce();
		}
	}

	public async void StartTurn()
	{
		Log.Info( "AI's turn started." );

		// Reset TU for all AI units (Characters on the opposing team)
		foreach ( var go in BattleMaster.Instance.OpposingUnitsList )
		{
			var ch = go?.Components.Get<Character>();
			if ( ch != null ) ch.TimeUnits = ZombieTurnTU;
		}

		await HandleAITurn();
	}

	private async Task HandleAITurn()
	{

		int activeRegionId = PickActiveRegionIdFromPlayers();

		// --- 1) Gather actors ---

		_activeZombies = BattleMaster.Instance.OpposingUnitsList
			.Select( go => go.Components.Get<Zombie>() )
			.Where( z => z != null && z.Health > 0)
			 .Where( z => activeRegionId < 0 || GetRegionIdForIndex( z.CurrentIndex ) == activeRegionId )
			.ToList();

		// Player goals (dedup indices)
		var playerGoals = BattleMaster.Instance.PlayerUnitsList
			.Select( go => go.Components.Get<Character>() )
			.Where( ch => ch != null && ch.Health > 0 && ch.Board != null && ch.Board.IsValidIndex( ch.CurrentIndex ) )
			  .Where( ch => activeRegionId < 0 || GetRegionIdForIndex( ch.CurrentIndex ) == activeRegionId )
			.Select( ch => ch.CurrentIndex )
			.Distinct()
			.ToList();

		// --- 2) Kick off flowfield jobs (windowed, goal-centric) ---
		var ffm = Scene.GetAllComponents<FlowFields>().FirstOrDefault();
		if ( ffm != null && playerGoals.Count > 0 )
		{
			// horizon of how far a zombie can go this turn (+padding happens inside the manager)
			int stepsHorizon = Math.Max( 8, (int)MathF.Ceiling( (float)ZombieTurnTU / Math.Max( 1, _activeZombies.FirstOrDefault()?.CostPerTile ?? 4 ) ) + 6 );

			foreach ( var goalIdx in playerGoals )
			{
				// This is non-blocking: it either returns a cached field or enqueues a job.
				_ = ffm.GetOrRequestField( goalIdx, stepsHorizon );
			}
		}

		// --- 3) Arm zombies for their turn ---
		foreach ( var z in _activeZombies )
		{
			z.TimeUnits = z.MaxTimeUnits;
			z.IsTakingTurn = true;
			if ( TickJitterMax > 0f )
				z.TickDelay = Math.Max( 0.01f, z.TickDelay + Game.Random.Float( 0f, TickJitterMax ) );
		}

		// Optional: tiny warmup to let 1�2 jobs advance a slice this frame
		// (keeps things snappy without blocking for full fields)
		await Task.FrameEnd();

		_aiTurnRunning = true;
		_sinceEnemy = float.MaxValue;

		// Zombies will, on their own tick, pull fields as they become ready (see below).

		while ( _aiTurnRunning )
			await Task.Delay( 5 );

		await Task.Delay( 75 );
		EndTurn();
	}

	public void NotifyZombieFinished( Zombie z )
	{
		if ( z == null ) return;
		if ( _activeZombies.Remove( z ) && _activeZombies.Count == 0 )
		{
			_aiTurnRunning = false;
		}
	}

	[Button( "End Turn" )]
	public void EndTurn()
	{
		Log.Info( "AI is done." );
		TacticalEvents.RaiseAIFinishedTurn();
	}

	

	private int GetRegionIdForIndex( int idx )
	{
		if ( Board == null || !Board.IsValidIndex( idx ) ) return -1;
		return Board.Data.RefAtIndex( idx ).RegionId; // you already stamped this
	}

	private int PickActiveRegionIdFromPlayers()
	{
		var players = BattleMaster.Instance?.PlayerUnitsList;
		if ( players == null || players.Count == 0 ) return -1;

		var counts = new Dictionary<int, int>();
		foreach ( var go in players )
		{
			var ch = go.Components.Get<Character>();
			if ( ch == null || ch.Health <= 0 || ch.CurrentIndex < 0 ) continue;

			int rid = GetRegionIdForIndex( ch.CurrentIndex );
			if ( rid < 0 ) continue;
			counts.TryGetValue( rid, out var c );
			counts[rid] = c + 1;
		}

		return counts.Count == 0 ? -1 : counts.OrderByDescending( kv => kv.Value ).First().Key;
	}
}



// tiny helper to avoid null checks clutter
public static class _Ext
{
	public static void Let<T>( this T self, Action<T> f ) where T : class
	{
		if ( self != null ) f( self );
	}
}

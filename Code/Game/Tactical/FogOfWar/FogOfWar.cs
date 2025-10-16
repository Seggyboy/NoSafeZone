using System;
using System.Collections.Generic;
using Sandbox;

/// <summary>
/// Data-oriented Fog of War. No Tile Components; everything is LUT-indexed.
/// Rendering is decoupled: subscribe to OnTileVisibilityChanged to tint/show tiles.
/// </summary>
public sealed class FogOfWar : Component
{
	[Property] public Board Board { get; set; }             // must expose: Width, Length, Height, Index(x,y,z)
	[Property] public BattleMaster BattleMaster { get; set; }

	[Property] public VisibilityScheduler VisibilityScheduler { get; set; }

	// Independent vis maps (player drives rendering; enemy is for AI/debug)
	[Property] public VisibilityMap PlayerVis { get; set; }
	[Property] public VisibilityMap EnemyVis { get; set; }

	[Property] public bool GodModePlayer { get; set; } = false;
	[Property] public int ActiveZ { get; set; } = 0;

	/// <summary>Central visibility state per tile (what the world "remembers").</summary>
	public VisibilityState[] TileState { get; private set; }

	private Action _visUpdatedHandler;

	/// <summary>Indices that were Visible last frame (to downgrade to Explored next pass).</summary>
	private readonly HashSet<int> _prevVisible = new();

	public static FogOfWar Instance { get; private set; }

	/// <summary>Renderer hook: subscribe and update your chunk/instances here.</summary>
	public static event Action<int /*index*/, VisibilityState> OnTileVisibilityChanged;

	private Action<int> _zChangedHandler;

	protected override void OnEnabled()
	{
		Instance = this;

		if ( Board == null ) Board = Scene.GetAllComponents<Board>().FirstOrDefault();
		if ( BattleMaster == null ) BattleMaster = Scene.GetAllComponents<BattleMaster>().FirstOrDefault();

		if ( Board == null )
		{
			Log.Warning( "[FOW] No Board found." );
			return;
		}
		_visUpdatedHandler = () => ApplyPlayerLayer( ActiveZ );
		TacticalEvents.VisibilityUpdatedEvent += _visUpdatedHandler;

		EnsurePlayerVis();
		EnsureEnemyVis();
		EnsureStateArray();

		TacticalEvents.StartPlayerTurnEvent += RebuildPlayerAndApply;


		_zChangedHandler = z => { ActiveZ = z; ApplyPlayerLayer( ActiveZ ); };
		TacticalEvents.ChangedLayerZEvent += _zChangedHandler;
	}

	protected override void OnDisabled()
	{
		TacticalEvents.StartPlayerTurnEvent -= RebuildPlayerAndApply;
		TacticalEvents.VisibilityUpdatedEvent -= _visUpdatedHandler;
		TacticalEvents.ChangedLayerZEvent -= _zChangedHandler;

		_prevVisible.Clear();
		Instance = null;
	}

	// ---------- Init ----------
	public void Initialize()
	{
		if ( Board == null ) return;

		EnsurePlayerVis();
		EnsureEnemyVis();
		EnsureStateArray();

		Array.Fill( TileState, VisibilityState.UnExplored );
		_prevVisible.Clear();

		RebuildPlayerAndApply();
		RebuildEnemyOnly();
	}

	private void EnsureStateArray()
	{
		int len = Board.Width * Board.Length * Math.Max( 1, Board.Height );
		if ( TileState == null || TileState.Length != len )
			TileState = new VisibilityState[len];
	}

	private void EnsurePlayerVis()
	{
		if ( PlayerVis == null ) PlayerVis = GameObject.AddComponent<VisibilityMap>();
		PlayerVis.Board = Board;
		PlayerVis.Initialize( Board.Width, Board.Length, Board.Height );
	}

	private void EnsureEnemyVis()
	{
		if ( EnemyVis == null ) EnemyVis = GameObject.AddComponent<VisibilityMap>();
		EnemyVis.Board = Board;
		EnemyVis.Initialize( Board.Width, Board.Length, Board.Height );
	}

	// ---------- Rebuild Entrypoints ----------
	private void RebuildPlayerAndApply()
	{
		if ( Board == null || PlayerVis == null ) return;

		// Step 1: downgrade previous Visible to Explored
		foreach ( var i in _prevVisible )
		{
			if ( TileState[i] == VisibilityState.Visible )
			{
				TileState[i] = VisibilityState.Explored;
				OnTileVisibilityChanged?.Invoke( i, VisibilityState.Explored );
			}
		}
		_prevVisible.Clear();

		if ( GodModePlayer )
		{
			ShowAllPlayerLayer();
			return;
		}

		// Step 2: collect spotters
		var spotters = CollectUnits( BattleMaster?.PlayerUnitsList );

		// Step 3: rebuild & decay memory
		int turn = BattleMaster?.TurnNumber ?? 0;
		foreach(var character in spotters)
		{
			VisibilityScheduler.RequestRefresh( character );
		}

		
	

	}

	private void RebuildEnemyOnly()
	{
		
		// No tile writes — enemy map is for AI/debug overlays
	}

	/// <summary>Call if a unit moves mid-turn to refresh vis immediately.</summary>
	public void RefreshForMovingUnit( Character mover )
	{
		if ( mover == null || Board == null ) return;
		int turn = BattleMaster?.TurnNumber ?? 0;

		if ( mover.Team == UnitTeam.Player )
		{
			var spotters = CollectUnits( BattleMaster?.PlayerUnitsList );
			foreach ( var character in spotters )
			{
				VisibilityScheduler.RequestRefresh( character );
			}
			ApplyPlayerLayer( ActiveZ );
		}
		else
		{
			var spotters = CollectUnits( BattleMaster?.OpposingUnitsList );
			foreach ( var character in spotters )
			{
				VisibilityScheduler.RequestRefresh( character );
			}
			// Player rendering not affected
		}
	}

	// ---------- Apply (Player map -> TileState + renderer hook) ----------
	private void ApplyPlayerLayer( int z )
	{
		if ( Board == null || PlayerVis?.VisibleNow == null ) return;
		int W = Board.Width, L = Board.Length, stride = W * L;
		if ( (uint)z >= (uint)Math.Max( 1, Board.Height ) ) return;

		int start = z * stride;
		int end = start + stride;

		// Defensive re-init
		if ( PlayerVis.VisibleNow.Length < end || PlayerVis.SeenEver.Length < end )
		{
			Log.Warning( "[FOW] PlayerVis buffers not sized to board; reinitializing." );
			EnsurePlayerVis();
			if ( PlayerVis.VisibleNow.Length < end ) return;
		}

		for ( int i = start; i < end; i++ )
		{
			bool now = PlayerVis.VisibleNow[i];
			byte mem = PlayerVis.SeenEver[i];

			var prev = TileState[i];
			VisibilityState next;

			if ( now )
			{
				next = VisibilityState.Visible;
				_prevVisible.Add( i );
			}
			else if ( mem > 0 )
			{
				next = VisibilityState.Explored;
			}
			else
			{
				next = VisibilityState.UnExplored;
			}

			if ( next != prev )
			{
				TileState[i] = next;
				OnTileVisibilityChanged?.Invoke( i, next );
			}
		}
	}

	private void ShowAllPlayerLayer()
	{
		if ( Board == null ) return;

		int W = Board.Width, L = Board.Length, stride = W * L;
		if ( (uint)ActiveZ >= (uint)Math.Max( 1, Board.Height ) ) return;

		int start = ActiveZ * stride;
		int end = start + stride;

		for ( int i = start; i < end; i++ )
		{
			if ( TileState[i] != VisibilityState.Visible )
			{
				TileState[i] = VisibilityState.Visible;
				OnTileVisibilityChanged?.Invoke( i, VisibilityState.Visible );
			}
			_prevVisible.Add( i );
		}
	}

	// ---------- Utils ----------
	private static List<Character> CollectUnits( List<GameObject> list )
	{
		var result = new List<Character>( list?.Count ?? 0 );
		if ( list == null ) return result;

		foreach ( var go in list )
		{
			var u = go?.GetComponent<Character>();
			// For data-only tiles, prefer units that know their LUT index or grid coords.
			// If you still rely on CurrentTile, keep this guard:
			if ( u != null && (u.CurrentIndex != -1 ))
				result.Add( u );
		}
		return result;
	}
}

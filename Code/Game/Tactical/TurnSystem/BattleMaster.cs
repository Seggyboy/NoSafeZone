using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Sandbox;

public sealed class BattleMaster : Component
{
	[Property] private Board board;
	[Property] private OpposingUnits opposingUnits;
	[Property] private PlayerUnits playerUnits;
	[Property] private AStarPathFinder pathFinder;
	[Property] private FlowFields flowFields;
	[Property] public GameObject PlayerUnitsContainer;
	[Property] public GameObject OpposingUnitsContainer;
	[Property] public HeightClassMap HeightClassMap;
	[Property] public GameObject SoldierPrefab;
	[Property] public OccupancyMap Occupancy { get; set; }

	[Property] public int ZombieCount => OpposingUnitsList.Count;
	[Property] public int PlayerUnitCount => PlayerUnitsList.Count;

	[Property] public List<GameObject> PlayerUnitsList = new();
	[Property] public List<GameObject> OpposingUnitsList = new();
	[Property] public List<Soldier> Soldiers;

	public static BattleMaster Instance { get; private set; }

	[Property] public EnemyType EnemyType = EnemyType.Zombie;
	[Property] public int NumEnemies = 1000;
	[Property] public int NumPlayerUnits = 4;

	[Property] GameObject M249Prefab { get; set; }
	[Property] GameObject M4Prefab { get; set; }
	public int TurnNumber { get; private set; } = 0;

	public bool WinConditionsMet { get; private set; } = false;

	protected override void OnEnabled()
	{
		Instance = this;
		board ??= Scene.GetAllComponents<Board>().FirstOrDefault();
		opposingUnits ??= Scene.GetAllComponents<OpposingUnits>().FirstOrDefault();
		playerUnits ??= Scene.GetAllComponents<PlayerUnits>().FirstOrDefault();
		flowFields ??= Scene.GetAllComponents<FlowFields>().FirstOrDefault();
		Occupancy ??= Scene.GetAllComponents<OccupancyMap>().FirstOrDefault();
		TacticalEvents.MapClosedEvent += CloseMap;
		TacticalEvents.AIFinishedTurnEvent += StartPlayerTurn;
		TacticalEvents.PlayerFinishedTurnEvent += StartAITurn;

		PlayerUnitsContainer = new GameObject { Name = "PlayerUnitsContainer" };
		OpposingUnitsContainer = new GameObject { Name = "OpposingUnitsContainer" };
	}

	protected override void OnDisabled()
	{
		TacticalEvents.MapClosedEvent -= CloseMap;
		TacticalEvents.AIFinishedTurnEvent -= StartPlayerTurn;
		TacticalEvents.PlayerFinishedTurnEvent -= StartAITurn;

		Instance = null;
	}

	public void SetParameters( EnemyType type, int numEnemies, int numPlayerUnits, List<Soldier> soldiers )
	{
		EnemyType = type;
		NumEnemies = numEnemies;
		NumPlayerUnits = numPlayerUnits;
		Soldiers = soldiers;
		Log.Info( $"SetParameters: Soldiers.Count = {soldiers?.Count ?? 0}" );
	}

	public void Initialize()
	{
		Log.Info( "BattleMaster: starting gameplay systems..." );
		if ( board == null ) { Log.Error( "BattleMaster: Board is null." ); return; }
		if ( HeightClassMap == null ) { Log.Error( "BattleMaster: HeightClassMap is null." ); return; }
		

		SpawnPlayerUnits();
		SpawnZombies();
		CreateWeapons();
		StartFirstTurn();
		ValidateAndFixDuplicateUnitIds();
	}

	private void CloseMap()
	{
		foreach ( var unit in PlayerUnitsList ) unit?.Destroy();
		foreach ( var unit in OpposingUnitsList ) unit?.Destroy();
		PlayerUnitsList.Clear();
		OpposingUnitsList.Clear();

		PlayerUnitsContainer?.Destroy();
		OpposingUnitsContainer?.Destroy();

		PlayerUnitsContainer = null;
		OpposingUnitsContainer = null;
	}




	public void SpawnZombies()
	{
		if ( board == null ) return;

		int zombiesPerCluster = 5;
		int numClusters = Math.Max( 1, NumEnemies / zombiesPerCluster );
		var rand = new Random();

		for ( int c = 0; c < numClusters; c++ )
		{
			int clusterX = rand.Next( 5, Math.Max( 6, board.Width - 5 ) );
			int clusterY = rand.Next( 5, Math.Max( 6, board.Length - 5 ) );

			for ( int i = 0; i < zombiesPerCluster; i++ )
			{
				// stop if we�ve spawned enough
				if ( OpposingUnitsList.Count >= NumEnemies ) return;

				int offsetX = rand.Next( -2, 3 );
				int offsetY = rand.Next( -2, 3 );

				int x = Math.Clamp( clusterX + offsetX, 0, board.Width - 1 );
				int y = Math.Clamp( clusterY + offsetY, 0, board.Length - 1 );
				int idx = board.Index( x, y, 0 );

				// data-driven checks (no Tile objects)
				ref readonly TileData td = ref board.Data.RefAtIndex( idx );
				bool notWalkable = td.HasFlag( TileFlags.Wall ) || td.HasFlag( TileFlags.Hallway ) || td.HasFlag( TileFlags.OuterEdge );
				bool occupied = Occupancy != null && Occupancy.IsBlocked( idx );
				if ( notWalkable || occupied ) continue;

				ZombieType typeToSpawn = GetRandomZombieType();
				if ( !GameConstants.AssetData.PrefabPaths.ZombiePrefabs.TryGetValue( typeToSpawn, out var path ) )
				{
					Log.Error( $"Zombie prefab path missing for type {typeToSpawn}" );
					continue;
				}

				var unit = GameObject.Clone( path );
				if ( unit == null ) { Log.Error( $"Failed to clone zombie prefab at '{path}'" ); continue; }

				unit.Parent = OpposingUnitsContainer;
				unit.Name = $"{typeToSpawn}_{c}_{i}";
				

				var zomb = unit.GetComponent<Zombie>();
				zomb.UnitId = UnitIdAllocator.NextEnemy();
				if ( zomb == null ) { Log.Error( "Zombie prefab missing Zombie component." ); unit.Destroy(); continue; }

				// place via Character shim (claims occupancy & snaps)
				zomb.SetIndex( idx );
				//zomb.SetPosition( HeightClassMap, board );   // <-- add this



				OpposingUnitsList.Add( unit );
			}
		}
	}

	public async Task SpawnPlayerUnits()
	{
		if ( Soldiers == null || Soldiers.Count == 0 )
		{
			Log.Warning( "SpawnPlayerUnits: no soldiers list provided." );
			return;
		}

		int columns = 4;
		int startX = 20;
		int startY = 12;

		for ( int i = 0; i < Soldiers.Count; i++ )
		{
			int ox = i % columns;
			int oy = i / columns;

			// sanity clamp to board
			int x = Math.Clamp( startX + ox, 0, board.Width - 1 );
			int y = Math.Clamp( startY + oy, 0, board.Length - 1 );
			int idx = board.Index( x, y, 0 );






			var unit = SoldierPrefab.Clone();
			unit.Parent = PlayerUnitsContainer;

			var comp = unit.GetComponent<Character>();
			comp.UnitId = UnitIdAllocator.NextPlayer();
			comp.SetAttributes( Soldiers[i] );

			unit.Name = $"{Soldiers[i].Ranks} {Soldiers[i].LastName}";

			

			comp.SetIndex( idx );
			comp.SetPosition( HeightClassMap, board );  
			PlayerUnitsList.Add( unit );
		}
		//var vicIdx = board.Index( startX + 4, startY + 4, 0 );
		//SpawnVehicle( vicIdx, 1000 );

		Log.Info( $"[Post-Spawn] PlayerUnitsList Count = {PlayerUnitCount}" );
	}

	private async void StartFirstTurn()
	{
		Log.Info( "starting player turn" );
		TacticalEvents.RaiseLevelLoaded();
		await Task.Delay( 100 );
		StartPlayerTurn();
	}

	public void CreateWeapons()
	{
		foreach ( var unit in PlayerUnitsList )
		{
			if ( unit == null ) continue;
			var character = unit.GetComponent<Character>();
			if ( character == null ) continue;

			// give first two units M249 if prefab provided
			if ( (unit == PlayerUnitsList[0] || unit == PlayerUnitsList[1]) && M249Prefab != null )
			{
				var go = M249Prefab.Clone();

				go.SetParent( unit );
				go.WorldTransform = unit.WorldTransform;

				var weapon = go.GetComponent<M249>();
				weapon.OwnerUnit = character;
				character.Weapon = weapon;
				weapon.Board = board;
				weapon.Audio = Scene.GetAllComponents<AudioMap>().FirstOrDefault();
				weapon.Occupancy = Occupancy;



				if ( weapon == null ) { Log.Warning( "M249 prefab missing M249 component." ); go.Destroy(); continue; }

				

				// optional offset
				weapon.WorldPosition += Vector3.Up * 65f + Vector3.Forward * 35f + Vector3.Right * 8f;
				Log.Info( $"Weapon {weapon.Name} created for unit {unit.Name}." );
			}
			else
			{
				var go = M4Prefab.Clone();
				go.SetParent( unit );
				go.WorldTransform = unit.WorldTransform;
				var weapon = go.GetComponent<Weapon>();
				weapon.OwnerUnit = character;
				character.Weapon = weapon;

				// ensure the model renderer exists (Weapon will create its own in OnAwake)
				weapon.WorldPosition += Vector3.Up * 77f + Vector3.Forward * 25f + Vector3.Right * 8f;
				Log.Info( $"Weapon {weapon.Name} created for unit {unit.Name}." );
			}
		}
	}

	public void StartPlayerTurn()
	{
		if ( ZombieCount <= 0 )
		{
			Log.Info( "All zombies defeated, player wins!" );
			WinConditionsMet = true;
			TacticalEvents.RaiseWinCondition();
			return;
		}
		if ( PlayerUnitCount <= 0 )
		{
			Log.Info( "All player units defeated, AI wins!" );
			WinConditionsMet = true;
			TacticalEvents.RaiseLossCondition();
			return;
		}

		TacticalEvents.RaiseStartPlayerTurn();
		Log.Info( "StartPlayerTurnEvent invoked." );
	}

	public void StartAITurn()
	{
		// Rebuild or update AI helpers here if needed (flow fields, etc.)
		// e.g., flowFields?.RebuildForTargets(PlayerUnitsList);  // (depends on your API)
		TacticalEvents.RaiseStartAITurn();
	}

	private ZombieType GetRandomZombieType()
	{
		var table = new List<ZombieType>
		{
			ZombieType.Biter, ZombieType.Biter, ZombieType.Biter, ZombieType.Biter,
			ZombieType.Gasser,
			ZombieType.Basher,
			ZombieType.Skitter,
			ZombieType.Weasel
		};
		return table[Game.Random.Int( 0, table.Count - 1 )];
	}



	// Option A: Reference-based (drag a prefab object into this field in the editor)
	[Group( "Prefabs" )][Property] public GameObject VehiclePrefabRef { get; set; }

	// Option B: Path-based (type the prefab asset path)
	[Group( "Prefabs" )][Property, ResourceType( "prefab" )] public string VehiclePrefabPath { get; set; }

	private int _nextVehicleId = 20000;

	public BaseVehicle SpawnVehicle( int centerIndex,  int? forcedUnitId = null )
	{
		if ( board == null || Occupancy == null ) { Log.Warning( "BattleMaster: Board/Occupancy not set." ); return null; }
		if ( !board.IsValidIndex( centerIndex ) ) { Log.Warning( "BattleMaster: invalid index." ); return null; }

		GameObject go = null;

		// Prefer reference-based if provided
		if ( VehiclePrefabRef != null )
		{
			go = VehiclePrefabRef.Clone(); // parent = null => scene root
		}
		

		if ( go == null ) { Log.Warning( "Failed to instantiate vehicle prefab." ); return null; }

		var v = go.GetComponent<BaseVehicle>();
		if ( v == null )
		{
			Log.Error( "Vehicle prefab missing BaseVehicle component." );
			go.Destroy();
			return null;
		}

		// Wire references if prefab left them blank
		v.Board ??= board;
		v.Occupancy ??= Occupancy;

		// Apply footprint + unique id (if you want to override defaults)
 
		v.UnitID = forcedUnitId ?? _nextVehicleId++;
		BaseVehicle.Registry.Register( v ); // register by ID
		Log.Info( $"{BaseVehicle.Registry.TryGetByUnitId( v.UnitID, out var veh )} {veh}"  );
													  // Place + claim footprint
		if ( !v.SetIndex( centerIndex ) )
		{
			Log.Warning( $"SpawnVehicle failed: tile blocked at {centerIndex}." );
			go.Destroy();
			return null;
		}

		return v;
	}

	/*public Task<bool> OrderVehicleToIndex( BaseVehicle v, int destIndex, float uPerSec = 350f )
		=> (v != null && v.IsValid()) ? v.MoveToIndexAsync( destIndex, uPerSec ) : Task.FromResult( false );

	public bool BoardVehicle( BaseVehicle v, Character c, int seat = 1 )
		=> (v != null && v.IsValid()) && v.TryEnter( c, seat );

	public bool DisembarkVehicle( BaseVehicle v, int seat )
		=> (v != null && v.IsValid()) && v.TryExit( seat );*/

	private void ValidateAndFixDuplicateUnitIds()
	{
		var seen = new HashSet<int>();

		void fix( Character c )
		{
			if ( c == null ) return;
			if ( !seen.Add( c.UnitId ) )
			{
				// release with OLD id, then assign NEW, then reclaim
				int oldId = c.UnitId;
				if ( c.CurrentIndex >= 0 ) c.Release( c.CurrentIndex ); // uses old id
				c.UnitId = UnitIdAllocator.NextAny();
				if ( c.CurrentIndex >= 0 ) c.TryClaim( c.CurrentIndex );
				Log.Warning( $"Duplicate Character ID {oldId} -> reassigned to {c.UnitId} on {c.GameObject?.Name}" );
			}
		}

	

		foreach ( var go in PlayerUnitsList ) fix( go?.GetComponent<Character>() );
		foreach ( var go in OpposingUnitsList ) fix( go?.GetComponent<Character>() );

		// If you keep a list of vehicles, iterate that.
		// If not, you can also scan the scene:

	}

}




public static class UnitIdAllocator
{
	// Separate streams (keeps IDs readable in logs; adjust ranges if you want)
	private static int _player = 0;   // 1.. 
	private static int _enemy = 10000;  // 10001..
	private static int _vehicle = 20000;  // 20001..
	private static int _generic = 30000;  // 30001.. (fallback)

	public static int NextPlayer() => Interlocked.Increment( ref _player );
	public static int NextEnemy() => Interlocked.Increment( ref _enemy );
	public static int NextVehicle() => Interlocked.Increment( ref _vehicle );
	public static int NextAny() => Interlocked.Increment( ref _generic );
}

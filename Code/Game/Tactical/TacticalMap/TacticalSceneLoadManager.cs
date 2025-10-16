using Sandbox;
using System.Threading.Tasks; 

public sealed class TacticalSceneLoadManager : Component
{
	[Property] Board board;
	[Property] BattleMaster battleMaster;
	[Property] GameManager GameManager;
	[Property] VisibilityMap PlayerVisibilityMap;
	[Property] VisibilityMap EnemyVisibilityMap;
	[Property] FogOfWar FogOfWar;
 	[Property] AudioMap AudioMap;
	[Property] OccupancyMap OccupancyMap;
	[Property] AStarManager AStarManager;
	[Property] TacticalScenePayload Payload;
	[Property] BoardVoronoiBaker BoardVoronoiBaker;
	[Property] HeightClassMap HeightClassMap;
	[Property] XenoTileRenderer TerrainRenderChunks;
	[Property] TerrainFeatureMaps TerrainFeatureMaps;
	[Property] FoliagePlacerPro FoliagePlacerPro;

	protected override void OnEnabled()
	{
		// Removed fire and forget.
		Payload = Scene.GetAllComponents<TacticalScenePayload>().FirstOrDefault();
		if ( Payload == null )
		{
			Log.Error( "TacticalSceneLoadManager: Payload not found in the scene! Creating default." );
			Payload = new TacticalScenePayload();

		}

		if ( GameManager == null )
		{
			GameManager = Scene.GetAllComponents<GameManager>().FirstOrDefault();

		}
		TacticalEvents.WinConditionMetEvent += Win;
	
		TacticalEvents.LossConditionMetEvent += Lose;

		if ( IsPayloadValid( Payload ) )
		{
			LoadTacticalMap( Payload.PlayerSoldiers, Payload.Width, Payload.Length, Payload.EnemyType, Payload.EnemyCount, Payload.Density, Payload.NumPlayerUnits );
		}
		else { Log.Error( "Payload not valid! Make one properly." ); }

		
		Payload.GameObject.Destroy(); // Clean up the payload after loading the map
	}

	[Button]
	
	public void Win()
	{

		Log.Info( "Win condition met!" );
		//GameManager.SetState( GameStates.TacticalDebrief );

	
	

		

		GameManager.SetState( GameStates.Traveling );
		


		// Handle loss condition, e.g., show defeat screen
	}

	[Button]
	public void Lose()
	{
		Log.Info( "Loss condition met!" );
		
		GameManager.SetState( GameStates.Traveling );
	
		



		// Handle loss condition, e.g., show defeat screen
	}

	protected override void OnDisabled()
	{
	

		TacticalEvents.WinConditionMetEvent -= Win;
		
		TacticalEvents.LossConditionMetEvent -= Lose;
		
	}

	private void BattleMaster_WinConditionMetEvent()
	{
		throw new System.NotImplementedException();
	}

	private async Task LoadTacticalMap( List<Soldier> PlayerUnits, int width = 25, int length = 25, EnemyType enemytype = EnemyType.Zombie, int enemyCount = 100, int density = 5, int numPlayerUnits = 5  )
	{
		// ShowLoadingScreen(); 
		await Task.Delay( 1000 );        // wait 2 s (show a splash / loading screen here)
		//HideLoadingScreen();
		if ( board == null )
		{
			board = Scene.GetAllComponents<Board>().FirstOrDefault();
			if ( board == null )
			{
				Log.Error( "TacticalSceneLoadManager: Board not found in the scene! Creating default." );
				board = new Board();
			}
		}

		if ( battleMaster == null )
		{
			battleMaster = Scene.GetAllComponents<BattleMaster>().FirstOrDefault();
			if ( battleMaster == null )
			{
				Log.Error( "TacticalSceneLoadManager: BattleMaster not found in the scene! Creating default." );
				battleMaster = new BattleMaster();
			}
		}
		board.SetParameters( width, length );
		BattleMaster.Instance?.SetParameters( enemytype, enemyCount, numPlayerUnits, PlayerUnits);

		// Set paramaters, then fire generation chain.    

		await board.Initialize();

		
		HeightClassMap.Initialize( board.Width, board.Length );
		HeightClassMap.BakeAll();

		TerrainFeatureMaps.Initialize( board.Width, board.Length );
		TerrainFeatureMaps.BuildAll();
		FoliagePlacerPro.BuildAll();
		FogOfWar.Initialize();

		OccupancyMap.Initialize();
		AStarManager.Initialize(board);

		AudioMap.Initialize( board.Width, board.Length, 1 );
		battleMaster.Initialize();


		BoardVoronoiBaker.BakeAll();

		//PlayerVisibilityMap.Initialize( board.Width, board.Length );
		//PlayerVisibilityMap.Board = board;
		//PlayerVisibilityMap.BuildOpaqueFromBoard();
		//EnemyVisibilityMap.Initialize( board.Width, board.Length );
		//EnemyVisibilityMap.Board = board;
		//EnemyVisibilityMap.BuildOpaqueFromBoard();

		
		TerrainRenderChunks.BuildAll();
		








	}

	public void EndBattle()
	{
		if ( GameManager == null)
		{
			GameManager = Scene.GetAllComponents<GameManager>().FirstOrDefault();
			if ( GameManager == null )
			{
				Log.Error( "TacticalSceneLoadManager: GameManager not found in the scene! Creating default." );
			}
		}
		// To do, create end of battle package for tactical debrief to read.
		// Also apply gained or lost resources/personnel to primary manifest.
		GameManager.SetState( GameStates.TacticalDebrief );
	}


	private bool IsPayloadValid( TacticalScenePayload payload )
	{
		if ( payload == null ) return false;

		if ( payload.PlayerSoldiers == null || payload.PlayerSoldiers.Count == 0 )
		{
			Log.Warning( "Payload.PlayerSoldiers is null or empty." );
			return false;
		}

		if ( payload.Width <= 0 || payload.Length <= 0 )
		{
			Log.Warning( $"Invalid map size: Width={payload.Width}, Length={payload.Length}" );
			return false;
		}

		if ( payload.NumPlayerUnits <= 0 )
		{
			Log.Warning( "Payload.NumPlayerUnits is not valid." );
			return false;
		}

		if ( payload.EnemyCount < 0 )
		{
			Log.Warning( "Payload.EnemyCount is negative." );
			return false;
		}

		// Optional: check if EnemyType is a valid enum value
		if ( !System.Enum.IsDefined( typeof( EnemyType ), payload.EnemyType ) )
		{
			Log.Warning( $"Payload.EnemyType is invalid: {payload.EnemyType}" );
			return false;
		}

		return true;
	}

}







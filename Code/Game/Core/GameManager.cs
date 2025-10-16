using Sandbox;

public sealed class GameManager : Component
{
	[Property] public GameStates CurrentState { get; private set; } = GameStates.Menu;

	private Dictionary<GameStates, string> SceneMap = new()
	{
		{ GameStates.Traveling, GameConstants.AssetData.TRAVELSCENE },
		{ GameStates.Tactical, GameConstants.AssetData.TACTICALSCENE },
		{ GameStates.GameOver, "DefeatScene" },
		{ GameStates.Menu, GameConstants.AssetData.MENUSCENE },
		{ GameStates.TacticalDebrief, "TacticalDebriefScene" },
		{ GameStates.Loadout, GameConstants.AssetData.LOADOUTSCENE }
	};

	protected override void OnAwake()
	{
		GameObject.Flags |= GameObjectFlags.DontDestroyOnLoad;
	}

	public void SetState( GameStates newState )
	{
		if ( newState == CurrentState ) return;
		if ( SceneMap.TryGetValue( newState, out var sceneName ) )
		{
			Scene.LoadFromFile( sceneName );

		}
		else
		{
			Log.Warning( $"No scene mapped for state {newState}" );
		}
		Log.Info( $"[GameManager] Switching from {CurrentState} to {newState}" );
		CurrentState = newState;

		
	}

	[Button]
	public void StartBattle()
	{
		GameObject payloadObj = new GameObject
		{
			Name = "TacticalScenePayload",
			Flags = GameObjectFlags.DontDestroyOnLoad
		};
		var payloadComp = payloadObj.AddComponent<TacticalScenePayload>();

		SetState( GameStates.Tactical );

	}

	public void StartBattle( TacticalScenePayload payload )
	{
		GameObject payloadObj = new GameObject
		{
			Name = "TacticalScenePayload",
			Flags = GameObjectFlags.DontDestroyOnLoad
		};
		var payloadComp = payloadObj.AddComponent<TacticalScenePayload>();
		payloadComp = payload;

		SetState( GameStates.Tactical );

	}


}



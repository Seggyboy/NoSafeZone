using Sandbox;


public class TacticalScenePayload : Component
{

	[Property] public int Width = 60;
	[Property] public int Length = 60;
	[Property] public EnemyType EnemyType = EnemyType.Zombie;
	[Property] public int EnemyCount = 35;
	[Property] public int Density = 5;
	[Property] public int NumPlayerUnits = 5;
	[Property] public List<Soldier> PlayerSoldiers;
	
	protected override void OnEnabled()
	{
		GameObject.Flags |= GameObjectFlags.DontDestroyOnLoad;
	}

}





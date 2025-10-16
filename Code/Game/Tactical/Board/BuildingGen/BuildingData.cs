using System;
using static Sandbox.Citizen.CitizenAnimationHelper;

public class BuildingDefinition
{
	public string Name;
	public int Width;
	public int Length;
	public int Stories;
	public int LayersPerStory = 2;
	public int MaxWindows;
	public int MinWindows;
	public string WallMaterial;
	public string FloorMaterial;
	public Model WindowModel;
	public Model FloorModel;
	public Model StraightWallModel;
	public Model CornerWallModel;
	public Model DoorModel;
	public Model WindowFrameModel;
	public Model DoorFrameModel;
	public BuildingType BuildingType;

	public BuildingDefinition( string name, int width, int length, int stories, int minWindows, int maxWindows, BuildingType buildingType)
	{
		Name = name;
		Width = width;
		Length = length;
		Stories = stories;
		MaxWindows = maxWindows;
		MinWindows = minWindows;
		BuildingType = buildingType;

		WindowModel = BuildingMaterialLookup.GetPartVariant( buildingType, WallPartType.Window ).Model;
		FloorModel = BuildingMaterialLookup.GetPartVariant( buildingType, WallPartType.Floor).Model;
		StraightWallModel = BuildingMaterialLookup.GetPartVariant( buildingType, WallPartType.StraightWall ).Model;
		CornerWallModel = BuildingMaterialLookup.GetPartVariant( buildingType, WallPartType.CornerWall ).Model;
		WindowFrameModel = BuildingMaterialLookup.GetPartVariant( buildingType, WallPartType.WindowFrame ).Model;
		DoorFrameModel = BuildingMaterialLookup.GetPartVariant( buildingType, WallPartType.Doorway ).Model;
		DoorModel = BuildingMaterialLookup.GetPartVariant( buildingType, WallPartType.Door ).Model;
		Random rand = new Random();


		
		
	}

	public void PickNewWallMaterial()
	{
		Random rand = new Random();
		WallMaterial = WindowFrameModel.GetMaterialGroupName( rand.Next( 1, WindowFrameModel.MaterialGroupCount - 1 ) );
		// dont include default (0)
	}

	public void PickNewFloorMaterial()
	{
		Random rand = new Random();
		FloorMaterial = FloorModel.GetMaterialGroupName( rand.Next( 1, FloorModel.MaterialGroupCount - 1 ) );
	}
		


	public static RoomBlueprint[] GenerateRooms( int buildingWidth, int buildingLength )
	{
		List<RoomBlueprint> rooms = new();

		// Define base sizes
		int midX = buildingWidth / 2;
		int midY = buildingLength / 2;

		// Split into 4 quadrants if space allows
		if ( buildingWidth >= 6 && buildingLength >= 6 )
		{
			rooms.Add( new RoomBlueprint { Type = "Living Room", X = 0, Y = 0, Width = midX, Length = midY } );
			rooms.Add( new RoomBlueprint { Type = "Kitchen", X = midX, Y = 0, Width = buildingWidth - midX, Length = midY } );
			rooms.Add( new RoomBlueprint { Type = "Bedroom", X = 0, Y = midY, Width = midX, Length = buildingLength - midY } );
			rooms.Add( new RoomBlueprint { Type = "Bathroom", X = midX, Y = midY, Width = buildingWidth - midX, Length = buildingLength - midY } );
		}
		else
		{
			// Fallback: just make it one big living space
			rooms.Add( new RoomBlueprint { Type = "Studio", X = 0, Y = 0, Width = buildingWidth, Length = buildingLength } );
		}

		return rooms.ToArray();
	}
}

public class RoomBlueprint
{
	public string Type;
	public int X, Y, Width, Length;
}



public static class BuildingData
{
	public static readonly List<BuildingDefinition> All = new()
{
	new BuildingDefinition("One Story House", 12, 7, 1, 3, 4, BuildingType.Residential),
	new BuildingDefinition("Two Story House", 12, 7, 2, 3, 4, BuildingType.Residential),
	new BuildingDefinition("Apartment Building", 14, 14, 4, 3, 4, BuildingType.Residential),
	new BuildingDefinition("Small Building", 5, 6, 1, 3, 6, BuildingType.Residential),
	new BuildingDefinition("Factory", 10, 10, 2, 8, 12, BuildingType.Industrial),
	new BuildingDefinition("Warehouse", 12, 12, 5, 7, 14, BuildingType.Industrial),
	new BuildingDefinition("Office", 8, 10, 3, 4, 6, BuildingType.Industrial ),

	/*new BuildingDefinition("Gas Station", 10, 7, 1, 4, 14, "tiles/concrete.vmat", "tiles/gasstationtile.vmat"),
	new BuildingDefinition("Mechanic Shop", 9, 9, 2, 2, 3, "tiles/sheetmetal.vmat", "tiles/concrete.vmat"),
	new BuildingDefinition("Apartment Block", 12, 10, 4, "tiles/brick.vmat", "tiles/laminate.vmat"),
	new BuildingDefinition("Police Station", 10, 10, 3, "tiles/concrete.vmat", "tiles/buffedfloor.vmat"),
	new BuildingDefinition("Medical Clinic", 8, 8, 2, "tiles/stucco.vmat", "tiles/white_tile.vmat"),

	new BuildingDefinition("Cottage", 6, 6, 1, "tiles/logs.vmat", "tiles/wood.vmat"),
	new BuildingDefinition("Barn", 14, 10, 2, "tiles/roughwood.vmat", "tiles/dirt.vmat"),
	new BuildingDefinition("Church", 10, 20, 2, "tiles/brick_stone.vmat", "tiles/carpet.vmat"),
	new BuildingDefinition("School", 16, 10, 3, "tiles/darkbrick.vmat", "tiles/linoleum.vmat"),
	new BuildingDefinition("Supermarket", 14, 14, 1, "tiles/corrugated.vmat", "tiles/linolium.vmat"),

	new BuildingDefinition("Military Barracks", 12, 8, 1, "tiles/green_metal.vmat", "tiles/rubber_floor.vmat"),
	new BuildingDefinition("Radio Shack", 6, 5, 1, "tiles/metalsiding.vmat", "tiles/wood.vmat"),
	new BuildingDefinition("Gun Store", 8, 8, 1, "tiles/concrete.vmat", "tiles/gasstationtile.vmat"),
	new BuildingDefinition("Caf�", 6, 8, 1, "tiles/brick.vmat", "tiles/marbletiles.vmat")*/
};

	public static BuildingDefinition GetRandom( Random rand )
	{

		if ( rand == null )
		{
			Log.Error( "GetRandom called with null Random � using fallback Rand." );
			rand = new Random(); // use Sandbox�s global RNG or your own shared one
		}

		var randChoice = All[rand.Int( 0, All.Count - 1 )];
		//Log.Info( $"Randomly selected building: {randChoice.Name}" );
		return randChoice;
	}

}

using System;

public static class GameConstants
{
	public static class Map
	{
		public const int LAYERHEIGHT = 45; // Height between each computed heightlevel
		public const int TILESIZE = 100;
		public const int WALLHEIGHT = 100;
		public const int CHUNKSIZE = 64;
	}

	public static class Game
	{
	}

	public static class Tactical
	{
		public static class PlayerActions
		{
			public static class Infantry
			{
				public const int CostPerTile = 4;
				public const int CostPerM4Shot = 3;
				public const int CostPerTurn = 2;
			}
			

		}

		public static class AIActions
		{
			public static class Biter
			{
				public const int CostPerTile = 3;
			}
		}

		
	}
	
	public static class Combat
	{

		public const float CRITCHANCE = 0.1f;
	}

	public static class Audio
	{
		public const string FOOTSTEP = "footstep";
		public const string DEATH = "unit.death";
	}



	public static class Resources
	{
		//=========Soldier Related Constants==========//

		public const int STARTINGSOLDIERS = 36;
		public const int MAXSOLDIERSPERSQUAD = 8; // Maximum number of soldiers in a squad
		public const int MAXSQUADS = 4; // Maximum number of squads a player can have
		public const int MAXHQMEMBERS = 4; // Maximum number of members in the HQ (PL, RTO, MEDIC, PSG)
		public const int MAXSOLDIERSPERHUMVEE = 4;
		public const int MAXSOLDIERSPERLMTV = 14; // Maximum number of soldiers that can fit in an LMTV
		public static bool IsHQRole( SoldierTypes type ) =>
			type == SoldierTypes.PlatoonLeader || type == SoldierTypes.PlatoonSergeant || type == SoldierTypes.RTO || type == SoldierTypes.Medic;


		/// <summary>
		/// FUEL RELATED CONSTANTS.
		/// </summary>
		/// 
		public const int HUMVEE_FUEL_CAPACITY = 25; // gallons
		public const int LMTV_FUEL_CAPACITY = 50; // gallons
		public const float BASE_EFFICIENT_SPEED = 60f; // speed at which vehicles are most efficient fuelwise
		public const int HUMVEE_RANGE = 150; // miles
		public const int LMTV_RANGE = 250; // miles
		public const float HUMVEE_GPM = 0.14f; // Gallons per mile
		public const float LMTV_GPM = 0.14f; // Gallons per mile



		/// <summary>
		/// WEIGHT RELATED CONSTANTS
		/// </summary>
		/// 

		public const int HUMVEE_CARRY_CAPACITY = 2000; // pounds
		public const int LMTV_CARRY_CAPACITY = 5000; // pounds
		public const int FOOD_WEIGHT = 1; // pounds per pound of food
		public const float AMMO_WEIGHT = 0.01875f; // pounds per round of ammo
		public const int WEIGHT_PER_PERSON = 150; // pounds per person
		public const float FUEL_WEIGHT = 7; // pounds per gallon of fuel

		/// FOOD RELATED CONSTANTS

		public const int FOODPERPERSON = 4; // pounds per person per day
		public const int DAILYMORALELOSS = 5; // morale loss per day

		/// <summary>
		/// MORALE RELATED CONSTANTS
		/// </summary>

		public const int RESTMORALEGAIN = 10; // morale gain per rest period






	}

	public static class Travel
	{

		public const int SECONDSPERGAMEHOUR = 40; // Note: doubled travel speed.
		public const int MAXCAMERASPEED = 20;
		public const float MAXVEHICLESPEED = 80; // Maximum speed of vehicles in mph
		public const float PIXELSPERMILE = 1f;

	}

	public static class AssetData
	{
		// These are static files that dont get overwritten at all.

		public const string REGIONFILE = "data/map/regions.json"; // File containing region data
		public const string STORYFILE = "data/events/story.json"; // File containing all stories
		public const string NAMEFILE = "data/characters/common_american_names.json";

		//============Scene Paths=================//

		public const string TRAVELSCENE = "scenes/travel.scene"; // Scene for the overmap
		public const string TACTICALSCENE = "scenes/tacticalmap.scene"; // Scene for the battle map
		public const string MENUSCENE = "scenes/menu.scene"; // Scene for the main menu
		public const string DEFEATSCENE = "scenes/defeat.scene"; // Scene for the defeat screen
		public const string LOADOUTSCENE = "scenes/loadout.scene";

		//=========Music Paths====================//

		public const string LOADOUTMUSIC = "sound/music/loadout.sound";
		public const string TACTICALMUSIC = "sound/music/combatfinal.sound";
		public const string MENUMUSIC = "sound/music/patience.sound";
		public const string DEFEATMUSIC = "sound/music/whatwelostgameover.sound";
		public const string TRAVELMUSIC = "sound/music/travelingmusic.sound";

		//======PREFAB PATHS=======//
		public static class PrefabPaths
		{
			

			public static Dictionary<ZombieType, string> ZombiePrefabs = new()
			{
				{ ZombieType.Biter, "prefabs/combat/ai/biter.prefab" },
				{ ZombieType.Gasser, "prefabs/combat/ai/gasser.prefab" },
				{ ZombieType.Weasel, "prefabs/combat/ai/weasel.prefab" },
				{ ZombieType.Basher, "prefabs/combat/ai/basher.prefab" },
				{ ZombieType.Skitter, "prefabs/combat/ai/skitter.prefab" }
			};
		}
	}



	public static class FileSystemData
	{
		public const string UNITDATAFILE = "units/unit_data.json"; // File for unit data	
		public const string PLAYERDATAFILE = "player_data.json"; // File for player data
		public const string SCENETRANSITIONFILE = "data/scenes/scene_transitions.json"; // File for scene transitions
		public const string TRAVELERFILE = "traveler.json"; // File containing traveler data
		public const string SAVEDATAFILE = "save_data.json"; // File for saving game state
		public const string SETTINGSFILE = "settings.json"; // File for game settings

	}

	public static class BuildingModelPaths
	{
		public static readonly Dictionary<(BuildingType, WallPartType), string> Paths = new()
	{
		// RESIDENTIAL
		{ (BuildingType.Residential, WallPartType.Doorway), "models/walls/doorframe_residential.vmdl" },
		{ (BuildingType.Residential, WallPartType.Door), "models/walls/door_residential.vmdl" },
		{ (BuildingType.Residential, WallPartType.StraightWall), "models/walls/straightwall_residential.vmdl" },
		{ (BuildingType.Residential, WallPartType.CornerWall), "models/walls/cornerwall.vmdl" },
		{ (BuildingType.Residential, WallPartType.Window), "models/walls/windowobj_residential.vmdl" },
		{ (BuildingType.Residential, WallPartType.WindowFrame), "models/walls/windowframe_residential.vmdl" },
		{ (BuildingType.Residential, WallPartType.Floor), "models/walls/floor_residential.vmdl" },

		// INDUSTRIAL
		{ (BuildingType.Industrial, WallPartType.Doorway), "models/walls/doorframe.vmdl" },
		{ (BuildingType.Industrial, WallPartType.Door), "models/walls/door_industrial.vmdl" },
		{ (BuildingType.Industrial, WallPartType.StraightWall), "models/walls/straightwall.vmdl" },
		{ (BuildingType.Industrial, WallPartType.CornerWall), "models/walls/cornerwall.vmdl" },
		{ (BuildingType.Industrial, WallPartType.Window), "models/walls/windowobj_residential.vmdl" }, // <- Add real path later
		{ (BuildingType.Industrial, WallPartType.WindowFrame), "models/walls/windowframe_industrial.vmdl" },
		{ (BuildingType.Industrial, WallPartType.Floor), "models/walls/floor_industrial.vmdl" },

		// MILITARY
		{ (BuildingType.Military, WallPartType.Doorway), "models/walls/doorframe.vmdl" },
		{ (BuildingType.Military, WallPartType.Door), "" }, // <- Add real path later
		{ (BuildingType.Military, WallPartType.StraightWall), "models/walls/straightwall.vmdl" },
		{ (BuildingType.Military, WallPartType.CornerWall), "models/walls/cornerwall.vmdl" },
		{ (BuildingType.Military, WallPartType.Window), "" }, // <- Add real path later
		{ (BuildingType.Military, WallPartType.WindowFrame), "models/walls/windowframe_industrial.vmdl" },
		{ (BuildingType.Military, WallPartType.Floor), "models/walls/basetile.vmdl" },

		// COMMERCIAL
		{ (BuildingType.Commercial, WallPartType.Doorway), "" },
		{ (BuildingType.Commercial, WallPartType.Door), "" },
		{ (BuildingType.Commercial, WallPartType.StraightWall), "" },
		{ (BuildingType.Commercial, WallPartType.CornerWall), "" },
		{ (BuildingType.Commercial, WallPartType.Window), "" },
		{ (BuildingType.Commercial, WallPartType.WindowFrame), "" },
		{ (BuildingType.Commercial, WallPartType.Floor), "" },
	};

		public static string GetModelPath( BuildingType type, WallPartType part )
		{
			if ( Paths.TryGetValue( (type, part), out var path ) && !string.IsNullOrWhiteSpace( path ) )
				return path;

			Log.Warning( $"[BuildingModelPaths] Missing model for ({type}, {part})" );
			return null;
		}

		public static class HallwayPaths
		{
			public const string CROSSWALL = "models/walls/hallways/crosswall_hallway.vmdl";
			public const string TWALL = "models/walls/hallways/twall_hallway.vmdl";
			public const string STRAIGHTWALL = "models/walls/hallways/straightwall_hallway.vmdl";
			public const string TWALLEDGE = "models/walls/hallways/twall_hallway_edge.vmdl";
		}
	}

	public static class Foliage
	{
		public static readonly List<string> Paths = new()
		{
			"models/rust_nature/overgrowth/bush_large_dense.vmdl_c",
			"models/rust_nature/overgrowth/bush_medium_dense.vmdl_c",
			"models/rust_nature/overgrowth/bush_sparse.vmdl_c",
		};
	}

	public static class Characters
	{

	}

	public static class Sprites
	{

	}


}

	



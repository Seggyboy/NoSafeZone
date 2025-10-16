using System;
using System.Diagnostics.Contracts;
using Sandbox;
using static Sandbox.Citizen.CitizenAnimationHelper;

/*public class Building : Component 
{
	public int Length => BuildingDefinition?.Length ?? 0;
	public int Width => BuildingDefinition?.Width ?? 0;
	public int Height => BuildingDefinition?.Stories ?? 0;

	[Property] public int BuildingID { get; set; }

	[Property] public Vector2 Origin { get; set; }

	[Property] BuildingTypes BuildingType { get; set; }

	[Property] public BuildingDefinition BuildingDefinition { get; set; }

	[Property] Dictionary<(int x, int y, int z), Tile> World { get; set; }

	[Property] public List<Tile> Tiles { get; set; } // all tiles within the bounds of the building. This class should be able to take in a world array and pull the tiles it needs into here. 
	// We'll switch to a dictionary of layers for the higher levels. keep it simple. the world only knows about level 1.
	[Property] public List<Tile> Edges { get; set; }
	[Property] public List<Tile> Doors  { get; set; }
	[Property] public List<Tile> Windows { get; set; }


	[Property] public Dictionary<int, List<Tile>> Rooms;

	[Property] public List<Tile> RoomEdges;

	[Property] public Random Rand { get; set; }

	[Property] BuildingSizes Size { get; set; }
	public void Initialize(Vector2 origin, BuildingDefinition buildingDefinition, int buildingID, Dictionary<(int x, int y, int z), Tile> world )
	{ 
		Origin = origin; 
		BuildingDefinition = buildingDefinition;
		BuildingID = buildingID;
		World = world;
		BuildingType = BuildingTypes.Rectangle;
		buildingDefinition.PickNewFloorMaterial();
		buildingDefinition.PickNewWallMaterial();
		GameObject.WorldPosition = origin;
		Size = ClassifyBuildingSize( Width, Length );
		Rand = new Random(BuildingID * 7919 );
		
		//foreachfloor

		PullTilesFromWorld();
		AssignBuildingWalls();	
		GenerateInteriors();
		ChooseWindowPosition();
		ChooseDoorPosition();
		ClearMemory();
		



	}

	public void ClearMemory()
	{
		// Internal data no longer needed after generation
		Tiles?.Clear();
		Tiles = null;

		Edges?.Clear();
		Edges = null;

		Doors?.Clear();
		Doors = null;

		Windows?.Clear();
		Windows = null;

		RoomEdges?.Clear();
		RoomEdges = null;

		// Clear and release BSP room data
		if ( Rooms != null )
		{
			foreach ( var kvp in Rooms )
			{
				kvp.Value?.Clear();
			}
			Rooms.Clear();
			Rooms = null;
		}

		// Optional: release building-specific RNG and definition
		Rand = null;
		BuildingDefinition = null;

		// ⚠️ Retain `World`, `Origin`, `BuildingID`, etc., if needed for board queries or interaction.
	}


	private void PullTilesFromWorld()
	{
		switch ( BuildingType )
		{
			case BuildingTypes.Rectangle:
				Tiles = PullRectangleTiles();
			break;
			default: Log.Info( BuildingType + " not implemented yet." );
				break;
			
		}


	}

	private void AssignBuildingWalls() 
	{
		switch(BuildingType)
		{

			case BuildingTypes.Rectangle:

				AssignRectangleWalls();
				break;
		}
		
		

	}





	public void AssignRectangleWalls()
	{
		Edges = new List<Tile>();
		Doors = new List<Tile>();
		Windows = new List<Tile>();
		foreach ( var tile in Tiles )
		{
			int localX = (int)tile.X - (int)Origin.x;
			int localY = (int)tile.Y - (int)Origin.y;

			// Edge tiles are walls

			if ( localX == 0 || localY == 0 || localX == Length - 1 || localY == Width - 1 )
			{
				// It's a wall
				tile.SetFlag( TileFlags.Wall );
				bool isCorner =
					(localX == 0 && localY == 0) ||
					(localX == 0 && localY == Width - 1) ||
					(localX == Length - 1 && localY == 0) ||
					(localX == Length - 1 && localY == Width - 1);

				if ( isCorner )
				{
					tile.SetFlag( TileFlags.Corner );
				}

				if ( localY == 0 )
				{
					tile.SetFlag( TileFlags.SouthWall );
				}
				if ( localY == Width - 1 )
				{
					tile.SetFlag( TileFlags.NorthWall );
				}
				if ( localX == 0 )
				{
					tile.SetFlag( TileFlags.WestWall );
				}
				if ( localX == Length - 1 )
				{
					tile.SetFlag( TileFlags.EastWall );
				}
				Edges.Add( tile );
				TileUtils.GenerateWall( tile, BuildingDefinition );
			}

		}
	}







	public List<Tile> PullRectangleTiles()
	{
		List<Tile> tiles = new List<Tile>();

		for ( int x = 0; x < Length; x++ )
		{
			for ( int y = 0; y < Width; y++ )
			{
				int tx = (int)Origin.x + x;
				int ty = (int)Origin.y + y;
				int tz = 0; // Assuming Z layer is 0

				if ( World.TryGetValue( (tx, ty, tz), out var tile ) )
				{
					tile.SetFlag( TileFlags.Generated );
					tile.BuildingID = BuildingID;
					TileUtils.AssignFloor( tile, BuildingDefinition );
					tiles.Add( tile );
				}
			}
		}

		return tiles;
	}



	public void ChooseDoorPosition()
	{
		var outerDoors = PlaceExteriorDoors();

		if ( outerDoors.Count == 0 )
			return;
		var candidates = new List<Tile>();
		Doors = new List<Tile>( outerDoors );


		foreach (var room in Rooms.Values)
		{
			foreach (var tile in room)
			{
				Log.Info( "Checking tile: " + tile );
				if ( tile.HasFlag( TileFlags.Hallway ) && !tile.HasFlag(TileFlags.THallway ))
				{
					candidates.Add( tile );
				}
			}
			if ( candidates.Count > 0 )
			{

				TileUtils.GenerateDoorFrame( candidates[Rand.Next( 0, candidates.Count - 1 )], BuildingDefinition );
			}
			else
			{
				//Log.Error( "Warning! No candidates for room placement on building " + BuildingID );
			}

		}

		
	}

	private List<Tile> PlaceExteriorDoors()
	{
		var outerCandidates = Edges
			.Where( t => !t.HasFlag( TileFlags.OuterEdge ) && !t.HasFlag( TileFlags.Corner ) && !t.HasFlag(TileFlags.Window))
			.ToList();

		if ( outerCandidates.Count == 0 )
			return new();

		int numOuterDoors = 1;
		switch(Size)
		{
			case BuildingSizes.Medium:
				numOuterDoors = 2;break;
			case BuildingSizes.Large:
				numOuterDoors = 4; break;
			case BuildingSizes.Huge:
				numOuterDoors = 4; break;
		}
		int spacing = Math.Max( 1, outerCandidates.Count / numOuterDoors );

		List<Tile> outerDoors = new();

		for ( int i = 0; i < numOuterDoors; i++ )
		{
			int index = i * spacing;
			if ( index >= outerCandidates.Count )
				break;

			var tile = outerCandidates[index];
			tile.SetFlag( TileFlags.Door );
			tile.SetFlag( TileFlags.Wall, false );
			TileUtils.GenerateDoorFrame( tile, BuildingDefinition );
			outerDoors.Add( tile );
		}

		return outerDoors;
	}

	public void ChooseWindowPosition()
	{
		var validEdges = Edges
			.Where( t => !t.HasFlag( TileFlags.Corner ) && !t.HasFlag( TileFlags.Door ) && !t.HasFlag( TileFlags.OuterEdge ) && !t.HasFlag( TileFlags.Window ) )
			.ToList();

		if ( validEdges.Count == 0 )
			return;


		Windows = new List<Tile>();

		foreach (var room in Rooms.Values)
		{
			List<Tile> edges = new();
			var numWindows = Rand.Int( 1,2 );
			if(numWindows > 0)
			{
				foreach ( var tile in room )
				{
					if ( validEdges.Contains( tile ) )
					{
						edges.Add( tile );
					}
				}

				int spacing = edges.Count / numWindows;


				for ( int i = 0; i < numWindows; i++ )
				{
					int index = i * spacing;
					if ( edges.Count < numWindows || edges.Count == 0 )
						continue;

					var tile = edges[index];
					var neighbors = TileUtils.GetAdjacentTiles( tile, World );
					if ( neighbors.Any( n => n.HasFlag( TileFlags.Window ) ) )
						continue;

					tile.SetFlag( TileFlags.Window );
					tile.SetFlag( TileFlags.Wall, false );
					TileUtils.GenerateWindowFrame( tile, BuildingDefinition );
					validEdges.Remove( tile );
					Windows.Add( tile );
				}
			}
			
		}
	}



	public bool IsValidDoorPosition( Tile tile, Dictionary<(int, int, int), Tile > world )
	{
		if ( tile == null || !World.ContainsKey( (tile.X, tile.Y, tile.Z ) ))
			return false;

		

		// Check North
		if ( tile.NorthWall )
		{
			var candidate = TileUtils.GetTileAt( tile.X, tile.Y + 1, 0, world );
			if(candidate.Road && candidate.IsWalkable)
			{
				return true;
			}
		}

		// Check South
		if ( tile.SouthWall )
		{
			var candidate = TileUtils.GetTileAt( tile.X, tile.Y - 1, 0, world ); 
			if ( candidate.Road && candidate.IsWalkable )
			{
				return true;
			}

		}

		// Check East
		if ( tile.EastWall )
		{
			var candidate = TileUtils.GetTileAt( tile.X +1, tile.Y, 0, world );
			if ( candidate.Road && candidate.IsWalkable )
			{
				return true;
			}

		}

		// Check West
		if ( tile.WestWall )
		{
			var candidate = TileUtils.GetTileAt( tile.X - 1, tile.Y, 0, world );
			if ( candidate.Road && candidate.IsWalkable )
			{
				return true;
			}

		}

		return false; // No valid accessible direction found
	}

	public void GenerateInteriors()
	{
		switch ( Size )
		{
			case BuildingSizes.Small:
				GenerateBSPRooms( minRoomSize: 6, maxDepth: 2, 1 ); // One room
				break;
			case BuildingSizes.Medium:
				GenerateBSPRooms( minRoomSize: 3, maxDepth: 3, 1 ); // 2-4 rooms
				break;
			case BuildingSizes.Large:
				GenerateBSPRooms( minRoomSize: 4, maxDepth: 5, 1 ); // 4-8 rooms
				break;
			case BuildingSizes.Huge:
				GenerateBSPRooms( minRoomSize: 6, maxDepth: 6, 2 ); // 6+ rooms
				break;
			default:
				GenerateBSPRooms( minRoomSize: 4, maxDepth: 3, 2 ); // Fallback
				break;
		}

		PlaceWalls();

	}

	public void PlaceWalls()
	{
		foreach ( var tile in RoomEdges)
		{
			TileUtils.AssignHallwayFlags( tile, RoomEdges, World );
			TileUtils.GenerateHallwayWall(tile, BuildingDefinition);
		}
		
			
		

	}




	//=============BSP STUFF=============//


	private int roomIDCounter = 0;
	public void GenerateBSPRooms(int minRoomSize, int maxDepth, int hallwaySize)
    {

		Rooms = new Dictionary<int, List<Tile>>();
        var rootRegion = new BSPRegion((int)Origin.x, (int)Origin.y, Width, Length, Rand);
        var leafRegions = rootRegion.SplitRecursive(minSize: minRoomSize, maxDepth: maxDepth );

		

		foreach (var leaf in leafRegions)
        {
            var roomTiles = new List<Tile>();
			for ( int x = leaf.X; x < leaf.X + leaf.Width; x++ )
			{
				for ( int y = leaf.Y; y < leaf.Y + leaf.Height; y++ )
				{


					var tile = TileUtils.GetTileAt( x, y, 0, World );
					if ( tile == null ) continue;
					tile.RoomID = roomIDCounter;
					roomTiles.Add( tile );
					
				}
			}
			Rooms.Add( roomIDCounter++, roomTiles );
		}

        Color[] roomColors = { Color.Red, Color.Green, Color.Blue, Color.Yellow, Color.Magenta, Color.Cyan, Color.Orange };
    
		RoomEdges = GetSplitEdgeTiles( rootRegion, hallwaySize );

	
		

		foreach ( var key in Rooms.Keys.ToList() )
		{
			Rooms[key] = Rooms[key]
				.Where( tile => !RoomEdges.Contains( tile ) )
				.ToList();
		}

	
	}

	public List<Tile> GetSplitEdgeTiles( BSPRegion region, int thickness = 1 )
	{
		List<Tile> edgeTiles = new();

		if ( region.LeftChild == null || region.RightChild == null )
			return edgeTiles;

		int half = thickness / 2;
		int startOffset = -half;
		int endOffset = (thickness % 2 == 0) ? half : half + 1;

		if ( region.WasSplitHorizontally )
		{
			for ( int offset = startOffset; offset < endOffset; offset++ )
			{
				int y = region.SplitLinePos + offset;
				for ( int x = region.X; x < region.X + region.Width; x++ )
				{


					var tile = TileUtils.GetTileAt( x, y, 0, World );
					if ( tile == null ) continue;
					if ( Tiles.Contains( tile ) )
					{
						edgeTiles.Add( tile );
					}
				}
			}
		}
		else
		{
			for ( int offset = startOffset; offset < endOffset; offset++ )
			{
				int x = region.SplitLinePos + offset;
				for ( int y = region.Y; y < region.Y + region.Height; y++ )
				{
					var tile = TileUtils.GetTileAt( x, y, 0, World );
					if ( tile == null ) continue;
					if ( Tiles.Contains( tile ) )
					{
						edgeTiles.Add( tile );
					}
				}
			}
		}

		// Recurse into children
		edgeTiles.AddRange( GetSplitEdgeTiles( region.LeftChild, thickness ) );
		edgeTiles.AddRange( GetSplitEdgeTiles( region.RightChild,  thickness ) );

		return edgeTiles;
	}


	public class BSPRegion
	{
		public int X, Y, Width, Height;
		public Random Rand;

		public BSPRegion LeftChild;
		public BSPRegion RightChild;
		public bool WasSplitHorizontally;
		public int SplitLinePos; // X or Y depending on WasSplitHorizontally

		public BSPRegion( int x, int y, int width, int height, Random rand )
		{
			X = x; Y = y; Width = width; Height = height; Rand = rand;
		}

		public List<BSPRegion> SplitRecursive( int minSize, int maxDepth, int currentDepth = 0 )
		{
			List<BSPRegion> leaves = new();

			if ( currentDepth >= maxDepth || (Width < minSize * 2 && Height < minSize * 2) )
			{
				leaves.Add( this );
				return leaves;
			}

			bool canSplitH = Height >= minSize * 2;
			bool canSplitV = Width >= minSize * 2;
			bool splitH = Rand.Float( 0f, 1f ) < 0.5f;

			if ( splitH && canSplitH )
			{
				int minSplit = minSize;
				int maxSplit = Height - minSize;
				if ( maxSplit <= minSplit )
				{
					leaves.Add( this );
					return leaves;
				}

				int splitY = Rand.Int( minSplit, maxSplit );
				SplitLinePos = Y + splitY;
				WasSplitHorizontally = true;

				LeftChild = new BSPRegion( X, Y, Width, splitY, Rand );
				RightChild = new BSPRegion( X, Y + splitY, Width, Height - splitY, Rand );
			}
			else if ( !splitH && canSplitV )
			{
				int minSplit = minSize;
				int maxSplit = Width - minSize;
				if ( maxSplit <= minSplit )
				{
					leaves.Add( this );
					return leaves;
				}

				int splitX = Rand.Int( minSplit, maxSplit );
				SplitLinePos = X + splitX;
				WasSplitHorizontally = false;

				LeftChild = new BSPRegion( X, Y, splitX, Height, Rand );
				RightChild = new BSPRegion( X + splitX, Y, Width - splitX, Height, Rand );
			}
			else
			{
				leaves.Add( this );
				return leaves;
			}

			leaves.AddRange( LeftChild.SplitRecursive( minSize, maxDepth, currentDepth + 1 ) );
			leaves.AddRange( RightChild.SplitRecursive( minSize, maxDepth, currentDepth + 1 ) );

			return leaves;
		}

		public void CollectSplitLines( BSPRegion region, List<(bool horizontal, int linePos, int x1, int y1, int x2, int y2)> lines )
		{
			if ( region.LeftChild == null || region.RightChild == null ) return;

			if ( region.WasSplitHorizontally )
			{
				lines.Add( (true, region.SplitLinePos, region.X, region.SplitLinePos, region.X + region.Width, region.SplitLinePos) );
			}
			else
			{
				lines.Add( (false, region.SplitLinePos, region.SplitLinePos, region.Y, region.SplitLinePos, region.Y + region.Height) );
			}

			CollectSplitLines( region.LeftChild, lines );
			CollectSplitLines( region.RightChild, lines );
		}


	}

	//========BUILDING SIZE LOGIC=========//

	public static BuildingSizes ClassifyBuildingSize( int width, int length )
	{
		int area = width * length;

		if ( area <= 60 ) return BuildingSizes.Small;
		else if ( area <= 256 ) return BuildingSizes.Medium;
		else if ( area <= 900 ) return BuildingSizes.Large;
		else return BuildingSizes.Huge;
	}
}








public enum BuildingTypes
{

	Rectangle,		//Most common — clean, efficient, easy to subdivide into rooms.
	LShape,			//Good for creating a courtyard or separating wings (e.g., offices vs. dorms).
	TShape,			///Central intersection with three wings — useful for schools, hospitals.
	HShape,			//Two parallel wings connected by a central corridor.
	UShape,			//Creates an inner yard or safe zone — ideal for motels, prisons.
	


}

public enum BuildingSizes
{
	Small,   // 6–10 tiles
	Medium,  // 11–16 tiles
	Large,   // 17–30 tiles
	Huge     // 31+ tiles
}


*/

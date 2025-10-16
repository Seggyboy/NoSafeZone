using static GameConstants;

public class ObjectSelection
{
	public Model Model { get; set; }
	public string Path { get; set; }
	public string Label { get; set; }
	public BuildingType Type { get; set; }
	public WallPartType Part { get; set; }

	public ObjectSelection( string path, BuildingType type, WallPartType part )
	{
		Path = path;
		Type = type;
		Part = part;
		Model = Model.Load( path );
		Label = $"{type} - {part}";
	}
}

public static class ObjectSelectionLibrary
{
	public static List<ObjectSelection> All { get; private set; } = new();

	static ObjectSelectionLibrary()
	{
		foreach ( var entry in BuildingModelPaths.Paths )
		{
			var (type, part) = entry.Key;
			var path = entry.Value;

			if ( string.IsNullOrWhiteSpace( path ) ) continue;

			var selection = new ObjectSelection( path, type, part );
			All.Add( selection );
		}
	}
}

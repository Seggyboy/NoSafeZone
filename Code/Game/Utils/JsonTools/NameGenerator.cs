using System;
using System.Text.Json;

public static class NameGenerator
{
	private static List<string> _names = new();
	private static bool _loaded = false;

	public static void LoadNames( string path )
	{
		if ( _loaded ) return;

		if ( FileSystem.Mounted.FileExists( path ) )
		{
			var json = FileSystem.Mounted.ReadAllText( path );
			_names = JsonSerializer.Deserialize<List<string>>( json );
			_loaded = true;
		}
		else
		{
			Log.Warning( $"NameGenerator: File not found at {path}" );
		}
	}

	public static string GetRandomName()
	{
		if ( _names is null || _names.Count == 0 )
			return "Unknown Soldier";

		return _names[Random.Shared.Next( _names.Count )];
	}
}


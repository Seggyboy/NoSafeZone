using System;
using static GameConstants;
public static class BuildingMaterialLookup
{
	public static PartVariant GetPartVariant( BuildingType type, WallPartType part )
	{
		var path = BuildingModelPaths.GetModelPath( type, part );
		if ( string.IsNullOrWhiteSpace( path ) )
		{
			Log.Warning( $"No model path found for {type} - {part}" );
			return new PartVariant( null );
		}

		var model = Model.Load( path );
		return new PartVariant( model );
	}
}


public struct PartVariant
{
	public Model Model;
	public List<string> ValidSkins;

	public PartVariant( Model model )
	{
		Model = model;
		ValidSkins = new List<string>();

		if ( model?.Materials != null )
		{
			foreach ( var mat in model.Materials )
			{
				if ( mat != null && !string.IsNullOrEmpty( mat.Name ) )
					ValidSkins.Add( mat.Name );
			}
		}

	}

	public string GetRandomSkin()
	{
		ValidSkins = new List<string>();
		Log.Info("Trying to get texture. There are " +  ValidSkins.Count + " skins in " + Model.Name);
		if ( Model?.Materials != null )
		{
			foreach ( var mat in Model.Materials )
			{
				if ( mat != null && !string.IsNullOrEmpty( mat.Name ) )
					ValidSkins.Add( mat.Name );
			}
		}

		if ( ValidSkins == null || ValidSkins.Count == 0 )
			return "default"; // or return null or throw — your choice

		
		Random rand = new Random();
		var material = ValidSkins[rand.Next( 0, ValidSkins.Count - 1 )];
		Log.Info( "Chose " + material );
		return material;
	}
}



public enum BuildingType
{
	Residential,
	Industrial,
	Medical,
	Police,
	Military,
	Commercial,
}

public enum MaterialUse
{
	CornerWall,
	Wall,
	Doorway,
	Door,
	WindowFrame,
	Window,
	Floor,
}

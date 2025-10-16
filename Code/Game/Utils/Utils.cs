using System;
using Sandbox;
public static class Utils
{
	public static T GetRandomEnumValue<T>() where T : Enum
	{
		var values = Enum.GetValues( typeof( T ) );
		return (T)values.GetValue( Random.Shared.Next( values.Length ) );
	}
}


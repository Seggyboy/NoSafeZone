using Sandbox;
using System;
using System.Collections.Generic;



public static class GameEvents
{
	public static event Action StartTacticalSceneEvent;
	public static event Action StartTravelSceneEvent;
	public static event Action StartLoadoutSceneEvent;
	public static event Action StartMenuSceneEvent;
	public static event Action StartDefeatSceneEvent;



	// Helper for logging event calls
	private static void LogEvent( string name )
	{


		Log.Info( $"[EVENT] {name} raised" );

	}

	public static void RaiseStartTacticalSceneEvent()
	{
		LogEvent( nameof( StartTacticalSceneEvent ) );
		StartTacticalSceneEvent?.Invoke();
	}

	public static void RaiseStartTravelSceneEvent()
	{
		LogEvent( nameof( StartTravelSceneEvent ) );
		StartTravelSceneEvent?.Invoke();
	}
	public static void RaiseStartLoadoutSceneEvent()
	{
		LogEvent( nameof( StartLoadoutSceneEvent ) );
		StartLoadoutSceneEvent?.Invoke();
	}
	public static void RaiseStartMenuSceneEvent()
	{
		LogEvent( nameof( StartMenuSceneEvent ) );
		StartMenuSceneEvent?.Invoke();
	}
	public static void RaiseStartDefeatSceneEventt()
	{
		LogEvent( nameof( StartDefeatSceneEvent ) );
		StartDefeatSceneEvent?.Invoke();
	}

}

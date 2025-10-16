using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

public sealed class MusicManager : Component
{
	[Property] public GameManager GameManager { get; set; }
	[Property] public float GlobalVolume { get; set; } = 0.4f;
	[Property] public string currentSoundEvent;
	[Property] private SoundHandle currentHandle;
	private Queue<string> queue = new();
	[Property] private GameStates lastKnownState = GameStates.Menu;

	// Define music for each game state
	private readonly Dictionary<GameStates, string> stateToMusic = new()
	{
		{ GameStates.Menu, GameConstants.AssetData.MENUMUSIC },
		{ GameStates.Traveling, GameConstants.AssetData.TRAVELMUSIC },
		{ GameStates.Tactical, "sound/music/soundtrack.sound" },
		{ GameStates.GameOver, GameConstants.AssetData.DEFEATMUSIC },
		{ GameStates.TacticalDebrief, ""},
		{ GameStates.Loadout , GameConstants.AssetData.LOADOUTMUSIC},
		{ GameStates.None, "" },
	};



	
	protected override void OnEnabled()
	{
		GameObject.Flags |= GameObjectFlags.DontDestroyOnLoad;
	}
	protected override void OnFixedUpdate()
	{
		if(currentHandle == null || currentHandle.Finished )
		{
			PlayStateTrack( GameManager.CurrentState );
		}
		else if ( GameManager.CurrentState != lastKnownState )
		{
			Log.Info( "SWITCHING TRACKS" );
			lastKnownState = GameManager.CurrentState;
			StopCurrent(false);
		}
	}

	protected override void OnDestroy()
	{
		StopCurrent(false);
		base.OnDestroy();
	}

	private void PlayStateTrack( GameStates state )
	{
		if ( stateToMusic.TryGetValue( state, out var trackPath ) )
		{
			PlayTrack( trackPath, true );
		}
	}

	public void PlayTrack( string path, bool fade = true )
	{
		
		if( currentHandle != null)
		{
			if ( !currentHandle.Finished )
				return; // Don't play again if it's already playing
		}
		

		if ( string.IsNullOrEmpty( path ) ) return;

		StopCurrent( fade );
		currentSoundEvent = path;
		currentHandle =null;
		currentHandle = Sound.Play( path );
		currentHandle.Volume = GlobalVolume;
	}

	public void QueueTrack( string path )
	{
		queue.Enqueue( path );
	}

	public void StopCurrent( bool fade = true )
	{
		if (currentHandle != null)
		{
			Log.Info( "STOPPINGMUSIC" );
			currentHandle.Stop();
			currentHandle = null;
		}
		
	}

	public void SetVolume( float newVolume )
	{
		GlobalVolume = newVolume;
		if ( currentHandle.IsValid )
			currentHandle.Volume = GlobalVolume;
	}

	private void FadeOutAndStop( SoundHandle handle, float duration )
	{
		handle.Stop( duration );
	}

	
}

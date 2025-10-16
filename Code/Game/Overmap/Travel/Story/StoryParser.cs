using System;
using System.Collections.Generic;
using System.IO;
using Sandbox;

public static class StoryParser
{
	public static List<StoryEvent> ParseEvents( string filePath )
	{
		if ( !FileSystem.Mounted.FileExists( filePath ) )
		{
			Log.Error( $"StoryParser: File not found at {filePath}" );
			return new List<StoryEvent>();
		}


		string json = FileSystem.Mounted.ReadAllText( filePath );
		List<StoryEventIntermediary> dirtyEvents = Json.Deserialize<List<StoryEventIntermediary>>( json );
		List<StoryEvent> cleanEvents = new List<StoryEvent>();
		Log.Info( $"StoryParser: Parsed {dirtyEvents.Count} dirty story events from file." );

		foreach ( var dirtyEvent in dirtyEvents )
		{
			cleanEvents.Add(CleanEvent( dirtyEvent ) );
		}

		return cleanEvents;
	}

	public static StoryEvent CleanEvent( StoryEventIntermediary dirtyEvent )
	{
		var storyEvent = new StoryEvent
		{
			Name = dirtyEvent.Name,
			Trigger = dirtyEvent.Trigger,
			Description = dirtyEvent.Description,
			Choices = new List<StoryChoice>(),
			Tags = new List<string>()
		};

		void TryAddChoice( string choiceText, string consequenceText, string consequenceCommands, string responseText )
		{
			if ( string.IsNullOrWhiteSpace( choiceText ) ) return;

			storyEvent.Choices.Add( new StoryChoice
			{
				Text = choiceText,
				Consequence = new StoryConsequence
				{
					Text = consequenceText,
					Response = responseText,
					Commands = ParseCommands( consequenceCommands )

				}
			} );
		}

		TryAddChoice( dirtyEvent.Choice1, dirtyEvent.Consequence1, dirtyEvent.Consequence1Commands, dirtyEvent.Consequence1Response );
		TryAddChoice( dirtyEvent.Choice2, dirtyEvent.Consequence2, dirtyEvent.Consequence2Commands, dirtyEvent.Consequence2Response );
		TryAddChoice( dirtyEvent.Choice3, dirtyEvent.Consequence3, dirtyEvent.Consequence3Commands, dirtyEvent.Consequence3Response );

		if ( !string.IsNullOrWhiteSpace( dirtyEvent.Tags ) )
		{
			storyEvent.Tags.AddRange( dirtyEvent.Tags.Split( ',', StringSplitOptions.RemoveEmptyEntries ) );
		}

		return storyEvent;
	}

	public static List<StoryCommand> ParseCommands( string raw )
	{
		var commands = new List<StoryCommand>();
		if ( string.IsNullOrWhiteSpace( raw ) )
			return commands;

		var parts = raw.Split( ',', StringSplitOptions.RemoveEmptyEntries );

		foreach ( var part in parts )
		{
			var trimmed = part.Trim();
			if ( string.IsNullOrWhiteSpace( trimmed ) ) continue;

			var tokens = trimmed.Split( ':', StringSplitOptions.RemoveEmptyEntries );
			if ( tokens.Length < 2 )
			{
				//Log.Warning( $"Invalid command format: '{trimmed}'" );
				continue;
			}

			var command = tokens[0].ToUpperInvariant();
			var target = tokens[1];
			var value = tokens.Length >= 3 ? tokens[2] : "";
			//Log.Info( $"Parsed command: {command}, target: {target}, value: {value}" );
			commands.Add( new StoryCommand
			{
				Command = command,
				Target = target,
				Value = value,
		
			} );
		}

		return commands;
	}


}

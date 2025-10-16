using System;
using Sandbox;
using SpriteTools;

public sealed class Traveler : Component
{
	[Property] CameraComponent Camera;
	[Property] ResourceSimulator ResourceSimulator;
	[Property] BackgroundScrollerParallax BackgroundScroller;
	[Property] ResourceTracker ResourceTracker;
	[Property] VehicleRenderer VehicleRenderer;
	[Property] SoldierTracker SoldierTracker;
	[Property] float SpeedMph = 70;
	[Property] public bool Moving = false;
	[Property] bool Locked = false;
	[Property] public float MilesTraveled = 0;
	[Property] private float SimulatedHourProgress = 0f;
	[Property] private float MilesThisHour = 0f;
	[Property] public float TotalMilesTraveled = 0f; // Total miles traveled in the game session
	[Property] public int CurrentHour = 6; // time 0-23
	[Property] public int TargetMiles = 1000;
	[Property] public int ConvoySpeed = 0;


	protected override void OnEnabled()
	{
		SoldierTracker = Scene.GetAllComponents<SoldierTracker>().FirstOrDefault();

	}

	protected override void OnDisabled()
	{
	
	}
	protected override void OnUpdate()
	{
		if (  Camera == null )
			return;
		if ( ResourceSimulator == null )
		{
			BootTraveler(); return;

		}


		SimulateGame();


	

		
	}


	public void BootTraveler()
	{
		ResourceSimulator = Scene.GetAllComponents<ResourceSimulator>().FirstOrDefault();
	
		ResourceTracker = Scene.GetAllComponents<ResourceTracker>().FirstOrDefault();
		

	}

	

	public void RestHours( int hours )
	{
		if ( !Moving )
		{
			for ( int x = 0; x < hours; x++ )
			{
				OnHourPassed();
			}
		}

	}

	


	public void SimulateGame()
	{

		SpeedMph = Math.Clamp( SpeedMph, 1f, GameConstants.Travel.MAXVEHICLESPEED );
		float gameHoursPassed = Time.Delta / GameConstants.Travel.SECONDSPERGAMEHOUR;

		if ( Moving )
		{
			float deltaMiles = SpeedMph * gameHoursPassed;
			ResourceSimulator.ConsumeVehicleFuel( deltaMiles, SpeedMph );
			MilesTraveled += deltaMiles;
			MilesThisHour += deltaMiles;
			TotalMilesTraveled += deltaMiles;

			if ( MilesTraveled >= TargetMiles )
			{
				DestinationReached();
			}

			

		}

		SimulatedHourProgress += gameHoursPassed;

		if ( SimulatedHourProgress >= 1f )
		{
			OnHourPassed();
			SimulatedHourProgress -= 1f; // retain fractional hours (e.g. 1.4 -> 0.4)
		}
		



	}

	private void OnHourPassed()
	{
		
		CurrentHour = (CurrentHour + 1) % 24; // Increment hour and wrap around at 24
		Log.Info( $"1 hour passed. Traveled: {MilesThisHour} miles. It is {CurrentHour}00. " );
		if ( ResourceSimulator != null )
		{
			ResourceSimulator.PassHour( MilesThisHour, SpeedMph );
		

			SoldierTracker.TravelOneHour((int) MilesThisHour);
			
				
			MilesThisHour = 0f;
		}
		else
		{
			Log.Error( "ResourceSimulator is not set!" );
		}
	}

	public void Travel(int destMiles, int startingSpeed)
	{
		TargetMiles = destMiles;
		ConvoySpeed = startingSpeed;
		MilesThisHour = 0f;
		MilesTraveled = 0f;
		StartMoving();

	}

	[Button( "Start Moving" )]
	public void StartMoving()
	{
		Log.Info( $"Trying to start moving. Traveling = {Moving}" );
		if ( !Moving )
		{
			Moving = true;
			SpeedMph = ConvoySpeed;
			foreach (var vehicle in VehicleRenderer.Vehicles )
			{
				if ( vehicle == null )
					continue;
				var spriteRenderer = vehicle.Components.Get<SpriteRendererLayer>();
				spriteRenderer.PlayAnimation( "rolling", true );
				
			}
			BackgroundScroller.StartScroll( 400 );
			TravelerEvents.RaiseConvoyMoving();
		}
		else
		{
			Log.Warning( "Traveler is already moving!" );
		}
	}

	[Button( "Stop Moving" )]
	public void StopMoving()
	{
		Log.Info( $"Trying to stop moving. Traveling = {Moving}" );
		if ( Moving )
		{
			Moving = false;
			SpeedMph = 0;
			Log.Info( "Traveler stopped moving." );

			foreach ( var vehicle in VehicleRenderer.Vehicles )
			{
				if ( vehicle == null )
					continue;
				var spriteRenderer = vehicle.Components.Get<SpriteRendererLayer>();
				spriteRenderer.PlayAnimation( "idle", true );
			}
			BackgroundScroller.StopScroll();
			TravelerEvents.RaiseConvoyStop();
		}
	
	}

	public void DestinationReached()
	{
		StopMoving();
		TravelerEvents.RaiseDestinationReachedEvent();
		MilesTraveled = 0f; // Reset traveled distance

	}

	public void SetDistance( int miles )
	{
		if ( miles < 0 )
		{
			Log.Error( "Distance cannot be negative!" );
			return;
		}
		TargetMiles = miles;
		MilesTraveled = 0f; // Reset traveled distance
		MilesThisHour = 0f; // Reset this hour's distance
		Log.Info( $"Traveler distance set to {TargetMiles} miles." );
	}




}


using System;
using System.IO;
using Sandbox;

public sealed class ResourceSimulator : Component
{
	[Property] ResourceTracker Tracker;

	[Property] VehicleRenderer VehicleTracker;

	[Property] SoldierTracker SoldierTracker;
	public bool IsInitialized { get; private set; } = false;	
	// this will not track anything to do with time. It just passes hours and drains fuel.
	protected override void OnEnabled()
	{
		
		SoldierTracker = Scene.GetAllComponents<SoldierTracker>().FirstOrDefault();

		if(!IsInitialized )
		{
			Initialize();
		}
		
	}

	protected override void OnUpdate()
	{
		if ( VehicleTracker == null )
		{
			VehicleTracker = Scene.GetAllComponents<VehicleRenderer>().FirstOrDefault();
		}
	}

	public void Initialize()
	{
		Tracker.SetFood( 780 );
		Tracker.SetFuel( 100 ); // Set initial fuel to full tank
		Tracker.SetAmmo( 2000 ); // Set initial ammo
		Tracker.SetMedicine( 10 ); // Set initial medicine
		Tracker.SetScrap( 50 ); // Set initial scrap
		GameObject.Flags |= GameObjectFlags.DontDestroyOnLoad; // Thanks Fortune.
		IsInitialized = true;
	}

	public void PassHour(float milesTraveled, float speedMPH)
	{
		if ( Tracker == null )
		{
			Log.Error( "ResourceSimulator: Tracker is not set!" );
			return;
		}
		// Simulate resource consumption
		var foodConsumed = ConsumeFood();



		Log.Info( $"Hour passed: Food consumed: {foodConsumed}");
	}


	public float ConsumeFuel( float milesTraveled, float speedMph, Vehicle vehicle )
	{

		

		// Scale fuel consumption linearly (you could use a curve for realism)
		float speedFactor = speedMph / GameConstants.Resources.BASE_EFFICIENT_SPEED;

		// Clamp to a minimum of 0.5 and max of 2.0 to avoid extreme values
		speedFactor = Math.Clamp( speedFactor, 0.5f, 2.0f );
		float fuelConsumed = 0;
		if ( vehicle is Humvee)
		{
			float adjustedGPM = GameConstants.Resources.HUMVEE_GPM * speedFactor;
			fuelConsumed = milesTraveled * adjustedGPM;
			vehicle.ConsumeFuel( fuelConsumed );
		

		}
		else if( vehicle is LMTV )
		{
			float adjustedGPM = GameConstants.Resources.LMTV_GPM * speedFactor;
			fuelConsumed = milesTraveled * adjustedGPM;
			vehicle.ConsumeFuel( fuelConsumed );
		
		}

		

		/*if ( Tracker.Fuel - fuelConsumed <= 0 || milesTraveled <= 0 )
		{
			TravelerEvents.RaiseOutOfFuelEvent();
			return 0f;
		}*/
			

		return fuelConsumed;
	}

	public float ConsumeVehicleFuel(float milesTraveled, float speedMPH)
	{
		if( VehicleTracker == null)
		{
			Log.Error( "Vehicle renderer null!" );
			return 0;

		}
		float totalConsumed = 0;
		
		foreach (var  vehicle in VehicleTracker.Vehicles )
		{
			var vehicleComp = vehicle.GetComponent<Vehicle>();
			if ( vehicleComp != null )
			{

				totalConsumed += ConsumeFuel( milesTraveled, speedMPH, vehicleComp );
				
				
			}
			else
			{
				Log.Error( "ConsumeVehicleFuel: Vehicle component does not exist!" );
			}
			
		}
		return totalConsumed;
	}
	public float ConsumeFood()
	{
		int foodConsumed = 0;
		if ( Tracker.Food > 0 )
		{
			
			foodConsumed = (GameConstants.Resources.FOODPERPERSON * Tracker.Soldiers) / 24;
			Tracker.ModFood( -foodConsumed );
		}
		return foodConsumed;
	}

	
}

using Sandbox;
using System;

public class Vehicle : Component
{

	[Property] public string VehicleName { get; set; } = "None"; // Default name, can be overridden in derived classes
	[Property] public int Health { get; set; } = 100; // health in percentage

	[Property] public int MaxHealth { get; set; } = 100; // health in percentage
	[Property] public float Fuel { get; set; }

	[Property] public int MaxFuel { get; set; } = 10; // fuel in gallons

	[Property] public int MaxOccupants { get; set; } = 5; // Default maximum occupants, can be overridden in derived classes
	

	public bool IsOperational => Health > 0 && Fuel > 0;
	[Property] public List<Soldier> Occupants { get; set; } = new();

	protected override void OnUpdate()
	{

	}


	public bool AddOccupant( Soldier soldier )
	{
		if ( soldier == null || Occupants.Contains( soldier ) ) return false;
		if ( Occupants.Count >= MaxOccupants )
		{
			Log.Warning( "LMTV is full." );
			return false;
		}

		Occupants.Add( soldier );
		soldier.CurrentVehicle = this;
		return true;
	}

	public void RemoveOccupant( Soldier soldier )
	{
		if ( Occupants.Remove( soldier ) )
		{
			soldier.CurrentVehicle = null;
		}
	}
	public void ConsumeFuel(float fuelConsumed) // called by the resourcesimulator. 
	{

		Fuel = Math.Clamp( Fuel - fuelConsumed, 0, MaxFuel );
		if (Fuel == 0)
		{
			TravelerEvents.RaiseOutOfFuelEvent();
		}
	}

	public bool IsFull()
	{
		return Occupants.Count >= MaxOccupants;
	}	

	public void Repair( int amount )
	{
		Health = Math.Clamp( Health + amount, 0, MaxHealth );
	}
}


public class LMTV : Vehicle
{


	protected override void OnEnabled()
	{
		Health = 100;
		VehicleName = "LMTV";
		MaxOccupants = GameConstants.Resources.MAXSOLDIERSPERLMTV;
		MaxFuel = GameConstants.Resources.LMTV_FUEL_CAPACITY;
		Fuel = MaxFuel; // Start full for now.
	}
	protected override void OnUpdate()
	{
		
	}
}


public class Humvee : Vehicle
{


	protected override void OnEnabled()
	{
		Health = 100;
		VehicleName = "Humvee";	
		MaxOccupants = GameConstants.Resources.MAXSOLDIERSPERHUMVEE;
		MaxFuel = GameConstants.Resources.HUMVEE_FUEL_CAPACITY;
		Fuel = MaxFuel; // Start full for now.
	}
	protected override void OnUpdate()
	{

	}
}

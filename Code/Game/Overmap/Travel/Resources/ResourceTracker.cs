using System;
using Sandbox;
using static GameConstants;

public sealed class ResourceTracker : Component
{
	[Property] public bool isInitialized { get; private set; } = false; // Flag to check if the tracker is initialized	


	[Property] public int Ammo { get; private set; } // individual rounds
	[Property] public float Fuel { get; private set; } // Gallons of fuel
	[Property] public int Food { get; private set; } // Pounds of food

	[Property] public int Medicine { get; private set; } // used to heal soldiers

	[Property] public int Scrap { get; private set; } // Used to repair vehicles
	[Property] public int Soldiers { get; private set; }

	[Property] public int numHumvees { get; private set; } = 2; // Number of Humvees in the convoy

	[Property] public int numLMTVs { get; private set; } = 2; // Number of LMTVs in the convoy
															  // This should probably be a reference to our vehicle list so we can taketh and addeth away. I dont wanna do that right now.


	[Property] public float MaxFuel;

	protected override void OnEnabled()
	{
		
		if(!isInitialized )
		{
			Initialize(); // Lazy init
		}	

	}

	public void Initialize()
	{
		GameObject.Flags |= GameObjectFlags.DontDestroyOnLoad; // Thanks Fortune.
		isInitialized = true;
	}	

	protected override void OnUpdate()
	{
		
		
	}



	public void ModAmmo( int amount )
	{
		Ammo += amount;
		TravelerEvents.RaiseAmmoChanged();

	}

	public void ModFuel( float amount )
	{
		Fuel = Math.Clamp(Fuel+amount, 0, MaxFuel); // this should be set to the max fuel capacity of the convoy.
		TravelerEvents.RaiseFuelChanged();
	}
	public void ModFood( int amount )
	{
		Food += amount;
		TravelerEvents.RaiseFoodChanged();
	}

	public void ModScrap( int amount )
	{
		Scrap += amount;
		TravelerEvents.RaiseScrapChanged();
	}
	public void ModMedicine( int amount )
	{

		Medicine += amount;
		TravelerEvents.RaiseMedicineChanged();
	}


	public void SetAmmo( int amount )
	{
		Ammo = amount;
		TravelerEvents.RaiseAmmoChanged();
	}

	public void SetFuel( float amount )
	{
		Fuel = amount;
		TravelerEvents.RaiseFuelChanged();
	}
	public void SetFood( int amount )
	{
		Food = amount;
		TravelerEvents.RaiseFoodChanged();
	}

	public void SetMedicine( int amount )
	{
		Medicine = amount;
		TravelerEvents.RaiseMedicineChanged();
	}

	public void SetScrap( int amount )
	{
		Scrap = amount;
		TravelerEvents.RaiseScrapChanged();
	}


	public void ResetResources()
	{
		Ammo = 0;
		Fuel = 0;
		Food = 0;
		Medicine = 0;
		Scrap = 0;
		
	}
}


/*
 * 	          GPM	FUEL TANK SIZE (GAL)	RANGE
HUMVEE	0.1428571429	25	               150Mi
LMTV	0.1428571429	50	               250Mi
FUEL TRUCK	N/A	500	N/A
 * 
 * 
VEHICLE CAPACITY (IB)
HUMVEE		2000
LMTV		5000
FUEL TRUCK		500 (GALLONS)
 * 
 * Combat Loads (Squad)			
Rounds	Grenades	Smoke
1SL	210	2	2
2RFL	210	2	2
2AR	800	1	2
2GL	210	12 (GL)	2
2TL	210	2	2
Squad Combat Load	1640	7	10
Platoon Combat Load	6560		
 * 
 * 
Starting Vehicles	Tank Capacity
Humvee	2	50
LMTV	2	100
 Fuel Truck	1	500
Convoy AVG GPM	0.5714285714	
 * 
 * 
 Starting Resources	Days/SquadCombatLoads/Miles	Weight
			
Food (IBs)	780	5.416666667	780
Ammo (Rounds)	10000	6.097560976	187.5
Fuel (Gallons)	650	1137.5	N/A
Morale (0-100)	85		
Units	32		4800
	FOOD CONSUMPTION/Day		
Per Person Food	4.5		
Soldiers	35		
Total	157.5		
 * 
 * 
 * 
 * 
 * 
 * 
 * TotalRange = (TotalGallonsAvailable) / (AvgConvoyGPM)
DaysOfFood = (TotalFoodLbs) / (4.5 * NumSoldiers)
Extra Fuel Penalty = (Current Load / Max Load) ^ 2
 **/

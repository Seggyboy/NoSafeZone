using Sandbox;

public sealed class RestMenu : Component
{
	[Property] ResourceTracker ResourceTracker { get; set; }
	[Property] ResourceSimulator ResourceSimulator { get; set; }

	[Property] SoldierTracker SoldierTracker { get; set; }

	[Property] VehicleRenderer VehicleRenderer { get; set; }


    protected override void OnStart()
    {
		ResourceTracker = Scene.GetAllComponents<ResourceTracker>().FirstOrDefault();
		ResourceSimulator = Scene.GetAllComponents<ResourceSimulator>().FirstOrDefault();
		SoldierTracker = Scene.GetAllComponents<SoldierTracker>().FirstOrDefault();
		VehicleRenderer = Scene.GetAllComponents<VehicleRenderer>().FirstOrDefault();
	}
    public void Rest(int hours) // exchange time for health
	{
		for ( int i = 0; i < hours; i++ )
		{
			Log.Info( "Resting Soldiers..." );
			ResourceSimulator.PassHour(0,0);

			foreach ( Soldier soldier in SoldierTracker.AllSoldiers )
			{
				soldier.RestOneHour();
			}
		}
			
		
	}

	public void Maintain (int scrapSpent ) //Player may exchange scrap for a maintainence call. 5 scrap = 10 health
	{
		if (ResourceTracker.Scrap < scrapSpent)
		{
			return;
		}
		int 
			healthGain = scrapSpent * 5;
		VehicleRenderer.RepairVehicles( healthGain );
		ResourceTracker.ModScrap( -scrapSpent );
		ResourceSimulator.PassHour( 0, 0 ); // pass an hour for the maintainence call.
	}

	public void Medkit(Soldier target) // exchange medicine for instant health
	{
		if ( ResourceTracker.Medicine < 1 )
		{
			return;
		}
		ResourceTracker.ModMedicine( -1 );
		target.Heal( 35 ); // one medkit for 35 health.
	}

}

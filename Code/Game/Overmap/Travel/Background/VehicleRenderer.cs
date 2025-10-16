
using System.Diagnostics.Metrics;
using Sandbox;
using SpriteTools;

public sealed class VehicleRenderer : Component
{
	[Property]GameObject HumveePrefab { get; set; }
	[Property] GameObject LMTVPrefab { get; set; }

	[Property] public List<GameObject> Vehicles = new();
	[Property] CameraComponent Cam;
	[Property] Vector2 VehicleSize = new( 8, 8 ); // Size of the vehicle sprites
	[Property] int Spacing;
	[Property] int XOffset = 30; // Offset for the X position of the vehicles
	[Property] int ZOffset = -10;
	[Property] int YOffset = -12; // Offset for the Y position of the vehicles	

	protected override void OnEnabled()
	{
		Vehicles ??= new();
		Vehicles.Clear(); // ← reset whatever the editor wrote

		CreateVehicle(VehicleType.LMTV, "LMTV" );	
		CreateVehicle( VehicleType.Humvee, "Humvee" );
		CreateVehicle( VehicleType.Humvee, "Humvee2" );
		CreateVehicle( VehicleType.LMTV, "LMTV2" );

		Log.Info( "Vehicle list length: " + Vehicles.Count );

		var counter = 0;

		foreach ( GameObject vic in Vehicles )
		{

			counter++;

			
			var spriteRenderer = vic.Components.Get<SpriteRendererLayer>();
			if(spriteRenderer == null)
			{
				Log.Error( "Vehicle prefab missing SpriteRendererLayer component." );
				continue;
			}
			spriteRenderer.SpriteFlags = SpriteFlags.DrawBackface;
			Vector3 offset = new Vector3( XOffset, counter * (VehicleSize.y + Spacing) + YOffset, ZOffset );
			vic.WorldPosition = offset;

		}
		

	}

	public void CreateVehicle( VehicleType type, string name )
	{

		switch(type)
		{
			case VehicleType.LMTV:
				var lmtv = LMTVPrefab?.Clone();
				Vehicles.Add( lmtv );
				return;
			case VehicleType.Humvee:
				var humvee = HumveePrefab?.Clone();
				Vehicles.Add(humvee );
				return;
			default:
				return;
		}


	
	}

	public void RepairVehicles(int amount)
	{
		foreach ( GameObject vehicle in Vehicles )
		{
			var vehicleComp = vehicle.Components.Get<Vehicle>();
			if ( vehicleComp != null )
			{
				vehicleComp.Repair( amount ); // Repair 10 health per call
			}

		}
	}

	

	protected override void OnUpdate()
	{
		

		
	}
}




public enum VehicleType
{
	LMTV,
	Humvee,
	FuelTruck,
}

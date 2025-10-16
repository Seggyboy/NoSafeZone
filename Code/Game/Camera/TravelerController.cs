using Sandbox;

public sealed class TravelerController : Component
{
	[Property] CameraComponent Camera { get; set; }

	[Property] VehicleSelectionUI VehicleUI { get; set; }
	[Property] MapUI MapUI { get; set; }
	public float lastClick = 0f;
	protected override void OnUpdate()
	{
		if (Camera == null)
		{
			Camera = Scene.GetAllComponents<CameraComponent>().FirstOrDefault();
			if ( Camera == null )
			{
				Log.Error( "TravelerController: CameraComponent not found in the scene." );
				return;
			}
		}

		if ( MapUI == null )
		{
			MapUI = Scene.GetAllComponents<MapUI>().FirstOrDefault();
			if ( MapUI == null )
			{
				Log.Error( "TravelerController: MapUI not found in the scene." );
				return;
			}
		}
		HandleInput();
	}

	public void HandleInput()
	{
		lastClick+=Time.Delta;
		if ( Input.Pressed( "attack1" ) && lastClick> 0.5  && !MapUI.ShouldDrawMap) // prevent crazy click spam and clicking the world when the map is open
		{
			lastClick = 0f; // Reset last click time
			var mousePos = Mouse.Position;
			Ray ray = Camera.ScreenPixelToRay( Mouse.Position );
			var result = Scene.Trace.Ray( ray, 10000f )
				.WithAnyTags( "vehicle" )
				.Run();
			var vehicle = result.GameObject.GetComponent<Vehicle>();
			VehicleUI.Open( vehicle );

		}
		

	}
}

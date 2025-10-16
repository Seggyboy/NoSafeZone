using Sandbox;
using System.Collections.Generic;

public sealed class BackgroundScrollerParallax : Component
{
	// === Editor Properties ===
	[Property] public GameObject Camera { get; set; }

	[Property] public Sprite Foreground { get; set; }
	[Property] public Sprite Midground { get; set; }
	[Property] public Sprite Background { get; set; }

	[Property] public bool Moving { get; set; } = true;
	[Property] public float ScrollDirection { get; set; } = 1f;  // 1 = forward, -1 = backward
	[Property] public float BaseSpeed { get; set; } = 1f;
	[Property] public int TilesPerLayer { get; set; } = 3;

	[Property] public float SpacingMultiplier { get; set; } = 0.98f;



	private Vector2 cameraViewSize;
	private readonly List<LayerRuntime> layers = new();

	// Dictionary for automated layer definitions
	private readonly Dictionary<int, LayerInfo> LayerDefinitions = new()
	{
		{ 0, new LayerInfo { HeightRatio = 0.5f, ZOffset = -2008f, Speed = 1.0f } }, // Foreground
		{ 1, new LayerInfo { HeightRatio = 0.2f,  ZOffset = -400f, Speed = 0.3f } }, // Midground
		{ 2, new LayerInfo { HeightRatio = 1f,  ZOffset = -11.6f,  Speed = 0.08f } }  // Background
	};

	private class LayerInfo
	{
		public float HeightRatio;
		public float ZOffset;
		public float Speed;
	}

	private class LayerRuntime
	{
		public List<GameObject> Tiles = new();
		public float ScrollSpeed;
		public float TileWidth;
		public float Spacing;
	}

	// === Setup ===
	protected override void OnStart()
	{
		if ( Camera == null )
		{
			Log.Error( "[Parallax] Missing camera reference." );
			return;
		}

		UpdateCameraViewSize();

		// Build layers automatically from the dictionary
		CreateLayer( 0, Foreground );
		CreateLayer( 1, Midground );
		CreateLayer( 2, Background );
	}

	private void UpdateCameraViewSize()
	{
		var cam = Camera.Components.Get<CameraComponent>();
		if ( cam == null )
		{
			Log.Error( "[Parallax] No CameraComponent found on assigned camera." );
			return;
		}

		float height = 12000;       // total visible vertical world units
		float width = 10000;                     // total visible horizontal world units

		cameraViewSize = new Vector2( width, height );
	}

	private void CreateLayer( int index, Sprite sprite )
	{
		if ( !LayerDefinitions.TryGetValue( index, out var def ) )
			return;
		if ( sprite == null )
			return;

		

		// Base dimensions derived from camera size and ratio
		float layerHeight = cameraViewSize.y * def.HeightRatio;
		if(index == 1 )
		{
			layerHeight = 8000;
		}
		float layerWidth = 10000;  // fill the entire visible width


		float spacing = layerWidth * SpacingMultiplier;
		

		var runtime = new LayerRuntime
		{
			ScrollSpeed = def.Speed,
			TileWidth = layerWidth,
			Spacing = spacing
		};

		for ( int i = 0; i < TilesPerLayer; i++ )
		{
			var tile = new GameObject( $"Tile{i}" );
			tile.Parent = GameObject;
			tile.WorldScale = Vector3.One;

			var rend = tile.Components.Create<SpriteRenderer>();
			rend.Billboard = SpriteRenderer.BillboardMode.None;
			rend.Sprite = sprite;
			rend.Lighting = false;
			rend.Size = new Vector2( layerWidth, layerHeight );

			tile.WorldPosition = new Vector3( 2000, (i - 1) * spacing, def.ZOffset );
			runtime.Tiles.Add( tile );
		}

		layers.Add( runtime );
	}

	protected override void OnUpdate()
	{
		if ( !Moving || Camera == null )
			return;

		foreach ( var layer in layers )
		{
			if ( layer.Tiles.Count == 0 )
				continue;

			float move = layer.ScrollSpeed * BaseSpeed * Time.Delta * ScrollDirection;
			float spacing = layer.Spacing;

			// Move all tiles
			for ( int i = 0; i < layer.Tiles.Count; i++ )
			{
				var tile = layer.Tiles[i];
				Vector3 pos = tile.WorldPosition;
				pos.y += move;

				// --- Simple wrap logic ---
				if ( ScrollDirection > 0 )
				{
					// Scrolling right/down → reset if off the end
					if ( pos.y > spacing )
						pos.y -= spacing * layer.Tiles.Count;
				}
				else
				{
					// Scrolling left/up → reset if off the start
					if ( pos.y < -spacing )
						pos.y += spacing * layer.Tiles.Count;
				}

				tile.WorldPosition = pos;
			}
		}
	}

	public void StartScroll(int speed)
	{
		Moving = true;
		BaseSpeed = speed;
	}

	public void StopScroll()
	{
		Log.Info( "Stopping Scroll." );
		Moving = false;
	}


	protected override void OnDisabled()
	{
		layers.Clear();
	}
}

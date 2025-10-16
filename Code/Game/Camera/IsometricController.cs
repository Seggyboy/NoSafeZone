using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;
using static GameConstants;

public sealed class IsometricController : Component
{
	[Property] public CameraComponent Camera { get; set; }

	[Property] public HeightClassMap HeightClassMap { get; set; }

	[Property] public BattleMaster BattleMaster { get; set; }
	[Property] public FogOfWar FogOfWarController { get; set; }

	[Property] public float MaxPickDistance { get; set; } = 10_000f;
	// Set this to "terrain" to match your XenoTileRenderer chunk tag
	[Property] public string TileHitTag { get; set; } = "terrain";

	[Property] public PlayerUnits PlayerUnits { get; set; }
	[Property] public bool PlayersTurn = false;
	[Property] public Board Board { get; set; }
	[Property] public OccupancyMap Occupancy { get; set; }

	[Property] public float BoundsPaddingTiles { get; set; } = 8f;

	// Selection / hover
	[Property] public Character HighLightedUnit;
	[Property] public Character SelectedUnit;
	[Property] public Character TargetUnit;
	[Property] public BaseVehicle HighlightedVehicle;
	[Property] public BaseVehicle SelectedVehicle;

	// Index-based “tiles”
	[Property] public int LastHighlightedIndex = -1;
	[Property] public int SelectedIndex = -1;
	public List<int> AccessibleIndices = new();

	[Property] public bool ControllerActive = false;
	[Property] PanelComponent TacticalMapHud { get; set; }

	// Z-layer
	private int _selectedZ = 0;
	[Property]
	public int SelectedZ
	{
		get => _selectedZ;
		set { if ( _selectedZ != value ) { _selectedZ = value; TacticalEvents.RaiseChangedLayerZEvent( value ); } }
	}
	public int ActiveZ => SelectedZ;

	// Camera (iso-ish orbit + ortho zoom)
	[Property] public float zoom = 50f;
	[Property] public float PanSpeed = 1200f;
	[Property] public float ZoomSpeed = 2f;
	public float MinZoom = 0.1f;
	public float MaxZoom = 1f;
	public float MaxOrthographicHeight;

	[Property] public ControllerStates State = ControllerStates.MoveAction;

	// Path viz
	[Property] Spline PathSpline { get; set; }
	private int _lastPathIndex = -1;
	private float _nextPathAt;
	private const float PathHzInterval = 0.05f;
	private float _nextOverlayAt;
	private const float OverlayHzInterval = 1f / 60f;

	// Accessible cache keys
	private Character _lastATUnit;
	private int _lastATStartIndex = -1;
	private int _lastATTimeUnits;
	private bool _accessibleDirty;

	// Attack tint edge trigger
	private Character _lastTintedTarget;
	private Color _lastTargetTint = Color.White;

	// Mouse hover
	private int _activeIndex = -1;      // current hovered index
	private int _hoverHighlightIndex = -1; // what we draw as a hover rect

	protected override void OnEnabled()
	{
		PathSpline ??= new Spline();
		Mouse.Visibility = MouseVisibility.Visible;

		Camera ??= Scene.GetAllComponents<CameraComponent>().FirstOrDefault();
		BattleMaster ??= Scene.GetAllComponents<BattleMaster>().FirstOrDefault();
		PlayerUnits ??= Scene.GetAllComponents<PlayerUnits>().FirstOrDefault();
		Occupancy ??= Scene.GetAllComponents<OccupancyMap>().FirstOrDefault();

		TacticalEvents.StartPlayerTurnEvent += () => { PlayersTurn = true; };
		TacticalEvents.StartAITurnEvent += () => { PlayersTurn = false; };
		TacticalEvents.MapGeneratedEvent += () => { ControllerActive = true; };
		TacticalEvents.MapClosedEvent += () => { ControllerActive = false; Clear(); };

		MaxOrthographicHeight = 2500;
	}

	private static ModelRenderer GetRenderer( Component c )
	{
		if ( c == null ) return null;
		return c.GameObject.GetComponent<ModelRenderer>()
			?? c.GameObject.Children.FirstOrDefault()?.GetComponent<ModelRenderer>();
	}

	private static void SetTint( Component c, Color color )
	{
		var mr = GetRenderer( c );
		if ( mr != null ) mr.Tint = color;
	}

	private void ClearSelectionTints()
	{
		if ( SelectedUnit != null ) SetTint( SelectedUnit, Color.White );
		if ( SelectedVehicle != null ) SetTint( SelectedVehicle, Color.White );
	}

	private void SelectCharacter( Character c )
	{
		ClearSelectionTints();
		SelectedUnit = c;
		SelectedVehicle = null;
		MarkAccessibleDirty();
	}

	private void SelectVehicle( BaseVehicle v )
	{
		ClearSelectionTints();
		SelectedVehicle = v;
		SelectedUnit = null;
	}

	protected override void OnFixedUpdate()
	{
		if ( !ControllerActive ) return;

		HandlePan();
		HandleZoom();
		HandleRotation();
		//HandleEnemySelection();
		DrawAccessibleTiles();

		// Hover highlight overlay @60 Hz
		if ( Time.Now >= _nextOverlayAt )
		{
			_nextOverlayAt = Time.Now + OverlayHzInterval;
			DrawHoverHighlight();
		}

		if ( !PlayersTurn ) return;

		LastShot += Time.Delta;

		switch ( State )
		{
			case ControllerStates.MoveAction: HandleMoveAction(); break;
			case ControllerStates.AttackAction: HandleAttackAction(); break;
			case ControllerStates.MenuAction: HandleMenuAction(); break;
		}
	}

	// ===== Selection & actions =====

	public void HandleMoveAction()
	{
		if ( !TryGetActiveIndex( out _activeIndex ) ) return;
		if(_activeIndex == -1 ) return;	
		SelectedIndex = _activeIndex;

		// Hover unit/vehicle on active index
		HighlightedVehicle = TryResolveSelectableAtIndex( _activeIndex, out HighLightedUnit, out var veh ) ? veh : null;

		// Click to select player unit / vehicle / move
		if ( Input.Pressed( "Attack1" ) )
		{
			// Prefer a character if present
			if ( HighLightedUnit != null && HighLightedUnit.Team == UnitTeam.Player )
			{
				if ( SelectedUnit != HighLightedUnit )
					SelectCharacter( HighLightedUnit );
				TargetUnit = null;
				return;
			}

			// Otherwise select a vehicle if present
			if ( HighlightedVehicle != null )
			{
				if ( SelectedVehicle != HighlightedVehicle )
					SelectVehicle( HighlightedVehicle );
				return;
			}

			// Nothing selectable: issue move if a unit selected
			if ( SelectedUnit != null && SelectedIndex >= 0 && !SelectedUnit.IsMoving && !SelectedUnit.Turning )
			{
				var q = SelectedUnit.GetOrderQueue();
				if ( q != null )
				{
					q.Enqueue( new MoveToOrder( SelectedIndex ) );
				}
				MarkAccessibleDirty();
				return;
			}

			if ( SelectedVehicle != null && SelectedIndex >= 0 )
			{
				Log.Info( "Trying to move." );
				// SelectedVehicle.MoveToIndex( SelectedIndex );
				return;
			}
		}

		if ( Input.Pressed( "Attack2" ) && SelectedUnit != null && SelectedIndex >= 0 && !SelectedUnit.IsMoving && !SelectedUnit.Turning )
		{
			var q = SelectedUnit.GetOrderQueue();
			if ( q != null )
			{
				q.Enqueue( new FaceOrder( SelectedIndex, 0.2f ) );
			}
		}

		// Tile highlight (edge-trigger)
		if ( LastHighlightedIndex != _activeIndex )
		{
			ClearHighlight( LastHighlightedIndex );
			ApplyHighlight( _activeIndex );
			LastHighlightedIndex = _activeIndex;
		}

		// DrawPath(); // optional if you want live path preview
	}

	public void HandleAttackAction()
	{
		if ( !TryGetActiveIndex( out _activeIndex ) ) return;

		// Hover unit on active index
		HighLightedUnit = ResolveUnitAtIndex( _activeIndex );

		if ( Input.Down( "Attack1" ) )
		{
			FireAtTarget();
		}
		else if ( Input.Down( "Attack2" ) )
		{
			StartMove();
			return;
		}

		// Highlight
		if ( LastHighlightedIndex != _activeIndex )
		{
			ClearHighlight( LastHighlightedIndex );
			ApplyHighlight( _activeIndex );
			LastHighlightedIndex = _activeIndex;
		}

		SelectedIndex = _activeIndex;
	}

	public void HandleMenuAction()
	{
		// Menu logic
	}

	// ===== Camera & input =====

	public float RotationSpeed = 100f;
	private float yaw = 45f;
	private Vector3 orbitTarget = Vector3.Zero;
	public float OrbitDistance = 2000f;
	public float OrbitHeight = 800f;
	[Property] public float OrbitPitch = 10f;

	private void HandleRotation()
	{
		if ( Input.Down( "rotateleft" ) ) yaw -= RotationSpeed * Time.Delta;
		if ( Input.Down( "rotateright" ) ) yaw += RotationSpeed * Time.Delta;

		float yawRad = yaw.DegreeToRadian();
		float pitchRad = OrbitPitch.DegreeToRadian();

		Vector3 offset = new Vector3(
			MathF.Cos( yawRad ) * OrbitDistance * MathF.Cos( pitchRad ),
			MathF.Sin( yawRad ) * OrbitDistance * MathF.Cos( pitchRad ),
			MathF.Sin( pitchRad ) * OrbitDistance + OrbitHeight
		);

		orbitTarget = GetCameraFocusPoint();
		Camera.WorldPosition = orbitTarget + offset;
		Camera.WorldRotation = Rotation.LookAt( orbitTarget - Camera.WorldPosition, Vector3.Up );
	}

	private Vector3 GetCameraFocusPoint()
	{
		Ray ray = new Ray( Camera.WorldPosition, Camera.WorldRotation.Forward );
		var plane = new Plane( Vector3.Up, 0 );
		var trace = plane.Trace( ray );
		return trace ?? Vector3.Zero;
	}

	private void HandlePan()
	{
		Vector3 move = Vector3.Zero;
		Vector3 f = Camera.WorldRotation.Forward.WithZ( 0 ).Normal;
		Vector3 r = Camera.WorldRotation.Right.WithZ( 0 ).Normal;

		if ( Input.Down( "Forward" ) ) move += f;
		if ( Input.Down( "Backward" ) ) move -= f;
		if ( Input.Down( "Right" ) ) move += r;
		if ( Input.Down( "Left" ) ) move -= r;
		if ( Input.Down( "Run" ) ) move *= 1.25f;

		if ( move.LengthSquared > 0f )
			Camera.WorldPosition += move * PanSpeed * Time.Delta;
	}

	private void HandleZoom()
	{
		float scroll = Input.MouseWheel.y;
		if ( scroll == 0f ) return;

		zoom = Math.Clamp( zoom - scroll * ZoomSpeed * 0.1f, MinZoom, MaxZoom );
		Camera.OrthographicHeight = MaxOrthographicHeight * zoom;
	}

	// ===== Paths / reachable =====

	private int _lastActiveIndexForPath = -1;

	public void CreatePath()
	{
		PathSpline ??= new Spline();

		if ( SelectedUnit == null || _activeIndex < 0 ) return;

		var points = AStarManager.Instance?.RequestWorldPath( SelectedUnit.CurrentIndex, _activeIndex, useReserveSystem: false );
		if ( points == null ) return;

		if ( AccessibleIndices.Count > 0 && !AccessibleIndices.Contains( _activeIndex ) ) return;

		PathSpline.Clear();
		foreach ( var p in points )
			PathSpline.AddPoint( new Spline.Point { Position = p } );
	}

	public void DrawPath()
	{
		if ( SelectedUnit == null || _activeIndex < 0 ) return;

		if ( _activeIndex != _lastActiveIndexForPath && !SelectedUnit.IsMoving && Time.Now >= _nextPathAt )
		{
			_nextPathAt = Time.Now + PathHzInterval;
			CreatePath();
			_lastActiveIndexForPath = _activeIndex;
		}

		if ( Time.Now < _nextOverlayAt ) return;

		if ( PathSpline.PointCount < 2 ) return;

		int maxSegments = Math.Min( PathSpline.PointCount - 1, 64 );
		for ( int i = 0; i < maxSegments; i++ )
		{
			Vector3 a = PathSpline.GetPoint( i ).Position;
			Vector3 b = PathSpline.GetPoint( i + 1 ).Position;
			DebugOverlay.Line( a, b, Color.Cyan.WithAlpha( 0.8f ), 0f );
		}
	}

	public void DrawAccessibleTiles()
	{
		if ( SelectedUnit == null )
		{
			AccessibleIndices.Clear();
			_lastATUnit = null;
			_lastATStartIndex = -1;
			_lastATTimeUnits = 0;
			_accessibleDirty = false;
			return;
		}

		if ( !_accessibleDirty &&
			 _lastATUnit == SelectedUnit &&
			 _lastATStartIndex == SelectedUnit.CurrentIndex &&
			 _lastATTimeUnits == SelectedUnit.TimeUnits &&
			 AccessibleIndices.Count > 0 )
		{
			return; // cached
		}

		_lastATUnit = SelectedUnit;
		_lastATStartIndex = SelectedUnit.CurrentIndex;
		_lastATTimeUnits = SelectedUnit.TimeUnits;
		_accessibleDirty = false;

		AccessibleIndices = AStarManager.Instance?.RequestAvailableTiles(
			SelectedUnit.CurrentIndex,
			SelectedUnit.TimeUnits,
			Tactical.PlayerActions.Infantry.CostPerTile
		) ?? new List<int>( 0 );
	}

	private void MarkAccessibleDirty()
	{
		_accessibleDirty = true;
		_lastPathIndex = -1;
		_lastActiveIndexForPath = -1;
	}

	// ===== Attack =====

	public float LastShot = 0f;

	public void FireAtTarget()
	{
		if ( SelectedUnit == null || _activeIndex < 0 ) return;
		if ( LastShot > 0.2f )
		{
			var q = SelectedUnit.GetOrderQueue();
			if ( q == null ) q.AddComponent<OrderQueue>();
				q.Enqueue( new ShootOrder( Board.IndexToWorldCenter( _activeIndex ) ) );
			LastShot = 0f;
		}
	}

	// ===== Turn & state =====

	[Button( "End Turn" )]
	public void EndTurn()
	{
		if ( !PlayersTurn ) { Log.Info( "It's not your turn!" ); return; }

		PlayerUnits.EndTurn();
		PlayersTurn = false;
		SelectedUnit = null;
		MarkAccessibleDirty();
		Clear();
	}

	public void Clear()
	{
		HighLightedUnit = null;
		SelectedUnit = null;
		SelectedIndex = -1;

		ClearHighlight( LastHighlightedIndex );
		LastHighlightedIndex = -1;
		_hoverHighlightIndex = -1;

		_lastTintedTarget = null;
		TargetUnit = null;
		PathSpline?.Clear();
	}

	public void StartAttack()
	{
		State = ControllerStates.AttackAction;
		SelectedUnit?.ModelRenderer.Set( "aim", true );
	}

	public void StartMove()
	{
		State = ControllerStates.MoveAction;
		SelectedUnit?.ModelRenderer.Set( "aim", false );
	}

	public void StartMenu() => State = ControllerStates.MenuAction;

	// ===== Helpers =====

	private bool TryGetActiveIndex( out int index )
	{
		index = -1;
		if ( Camera == null || Board == null ) return false;

		var ray = Camera.ScreenPixelToRay( Mouse.Position );

		var tb = Scene.Trace.Ray( ray.Position, ray.Position + ray.Forward * MaxPickDistance )
					   .IgnoreGameObject( Camera.GameObject );

		if ( !string.IsNullOrWhiteSpace( TileHitTag ) )
			tb = tb.WithTag( TileHitTag );

		var tr = tb.Run();
		if ( !tr.Hit ) return false;

		var hitPos = tr.HitPosition;
		if(hitPos.z < 0f ) return false;  // Below ground	
										  // Only accept if on-board; layer handled inside WorldToIndex if you encode Z
		index = Board.WorldToIndex( hitPos );
		return index >= 0;
	}

	private Character ResolveUnitAtIndex( int idx )
	{
		if ( idx < 0 || Occupancy == null ) return null;
		if ( !Occupancy.TryGet( idx, out int unitId ) || unitId < 0 ) return null;
		return Scene.GetAllComponents<Character>().FirstOrDefault( u => u.UnitId == unitId );
	}

	private bool TryResolveSelectableAtIndex( int idx, out Character ch, out BaseVehicle veh )
	{
		ch = null; veh = null;
		if ( idx < 0 || Occupancy == null ) return false;

		if ( !Occupancy.TryGet( idx, out int unitId ) || unitId < 0 )
			return false;

		ch = Scene.GetAllComponents<Character>().FirstOrDefault( u => u.UnitId == unitId );
		if ( ch != null ) return true;

		if ( BaseVehicle.Registry.TryGetByUnitId( unitId, out var v ) && v != null )
		{
			veh = v;
			return true;
		}

		return false;
	}

	// === Hover/selection highlighting (index-based) ===

	private void ApplyHighlight( int index )
	{
		_hoverHighlightIndex = index;
	}

	private void ClearHighlight( int index )
	{
		if ( index == _hoverHighlightIndex )
			_hoverHighlightIndex = -1;
	}

	private void DrawHoverHighlight()
	{
		if ( _hoverHighlightIndex < 0 || Board == null ) return;

		// Compute the tile rectangle at Z-layer (ground footprint)
		Board.FromIndex( _hoverHighlightIndex, out int x, out int y, out int z );
		float ts = GameConstants.Map.TILESIZE;
		float az = HeightClassMap.GetHeightMeters( x, y ) + 5f;
		Vector3 center = Board.GridToWorldCenter( x, y, z );
		Vector3 ca = new Vector3( center.x, center.y, az );
		var c = Color.Green.WithAlpha( 0.8f );
		var r = ts / 2;
		var top = ca + (Vector3.Up * 5);
		if (HighLightedUnit != null)
		{
			var isPlayer = HighLightedUnit.Team == UnitTeam.Player;
			c = isPlayer ? Color.Cyan.WithAlpha( 0.8f ) : Color.Red.WithAlpha( 0.8f );
			r *= 1.1f;
			top += Vector3.Up * 2f;
		}
	

			
		float dur = 0f; // redraw every frame

		DebugOverlay.Cylinder( new Capsule( ca, top , r), duration: dur, color: c , segments: 24);
	

		
	}

	// ==============================
	// === Bounds helpers (unchanged)
	// ==============================

	public bool TryGetGroundAABB( out BBox rectWorld )
	{
		rectWorld = default;
		if ( Camera == null ) return false;

		var sr = Camera.ScreenRect;

		Vector2 tl = new Vector2( sr.Left, sr.Top );
		Vector2 tr = new Vector2( sr.Right, sr.Top );
		Vector2 br = new Vector2( sr.Right, sr.Bottom );
		Vector2 bl = new Vector2( sr.Left, sr.Bottom );

		var plane = new Plane( Vector3.Up, 0f );
		Vector3 mins = new( float.PositiveInfinity );
		Vector3 maxs = new( float.NegativeInfinity );
		int hits = 0;

		foreach ( var p in new[] { tl, tr, br, bl } )
		{
			var ray = Camera.ScreenPixelToRay( p );
			var hit = plane.Trace( ray );
			if ( hit.HasValue )
			{
				var w = hit.Value; w.z = 0f;
				mins = Vector3.Min( mins, w );
				maxs = Vector3.Max( maxs, w );
				hits++;
			}
		}

		if ( hits == 0 ) return false;
		rectWorld = new BBox( mins, maxs );
		return true;
	}

	[Property] public int PreloadRadiusTiles { get; set; } = 64;

	public bool TryGetFixedPreloadBounds( Board board, int radiusTiles,
		out int minX, out int minY, out int maxX, out int maxY )
	{
		minX = minY = maxX = maxY = 0;
		if ( board == null || Camera == null ) return false;

		Vector3 focus = GetCameraFocusPoint();

		board.WorldToGrid( focus, out int cx, out int cy, out _ );

		int r = Math.Max( 0, radiusTiles );
		minX = Math.Clamp( cx - r, 0, board.Width - 1 );
		maxX = Math.Clamp( cx + r, 0, board.Width - 1 );
		minY = Math.Clamp( cy - r, 0, board.Length - 1 );
		maxY = Math.Clamp( cy + r, 0, board.Length - 1 );

		return minX <= maxX && minY <= maxY;
	}

	public bool TryGetVisibleTileBounds( Board board, float paddingTiles, out int minX, out int minY, out int maxX, out int maxY )
	{
		minX = minY = maxX = maxY = 0;
		if ( board == null ) return false;
		if ( !TryGetGroundAABB( out var rect ) ) return false;

		float t = GameConstants.Map.TILESIZE;

		int rx0 = (int)MathF.Floor( rect.Mins.x / t );
		int ry0 = (int)MathF.Floor( rect.Mins.y / t );
		int rx1 = (int)MathF.Floor( (rect.Maxs.x - 0.001f) / t );
		int ry1 = (int)MathF.Floor( (rect.Maxs.y - 0.001f) / t );

		int pad = (int)MathF.Ceiling( paddingTiles );

		minX = Math.Max( 0, rx0 - pad );
		minY = Math.Max( 0, ry0 - pad );
		maxX = Math.Min( board.Width - 1, rx1 + pad );
		maxY = Math.Min( board.Length - 1, ry1 + pad );
		return true;
	}
}

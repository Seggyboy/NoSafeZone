using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Sandbox;

public class BaseVehicle : Component
{
	// ---------- World / systems ----------
	[Property] public string VehicleName { get; set; } = "BaseVehicle";
	[Property] public Board Board { get; set; }
	[Property] public OccupancyMap Occupancy { get; set; }
	[Property] public AudioMap AudioMap { get; set; }

	// ---------- Gameplay ----------
	[Property] public int Health { get; set; } = 100;
	[Property] public int sizeX { get; set; } = 3;
	[Property] public int sizeY { get; set; } = 2;

	[Property] public int CurrentIndex { get; set; } = -1; // board center index
	[Property] public int UnitID { get; set; } = 12789;

	// ---------- Fuel (optional) ----------
	[Property] public float FuelCapacity { get; set; } = 100f;
	[Property] public float CurrentFuel { get; set; } = 100f;
	[Property] public float BurnRateAtFullThrottle { get; set; } = 0.04f; // fuel / sec at full throttle
	[Property] public bool IsOperational { get; set; } = true;

	// ---------- Physics / handling ----------
	[Group( "Physics" )][Property] public Rigidbody Body { get; set; }           // auto-created if missing
	[Group( "Physics" )][Property] public float Mass { get; set; } = 1400f;      // kg
	[Group( "Physics" )][Property] public Vector3 LocalCOM { get; set; } = new( 50f, 0f, -20f ); // mm-ish; forward, right, down
	[Group( "Physics" )][Property] public float LinearDamping { get; set; } = 0.05f;
	[Group( "Physics" )][Property] public float AngularDamping { get; set; } = 0.1f;

	[Group( "Chassis" )][Property] public float WheelBase { get; set; } = 2.6f;  // meters (front axle to rear axle)
	[Group( "Chassis" )][Property] public float TrackWidth { get; set; } = 1.55f;// meters (left↔right)
	[Group( "Chassis" )][Property] public float WheelRadius { get; set; } = 0.34f;

	[Group( "Suspension" )][Property] public float RestLength { get; set; } = 0.28f;  // meters
	[Group( "Suspension" )][Property] public float MaxCompression { get; set; } = 0.22f;
	[Group( "Suspension" )][Property] public float SpringStrength { get; set; } = 30000f; // N/m
	[Group( "Suspension" )][Property] public float DamperStrength { get; set; } = 3500f;  // N·s/m

	[Group( "Tires" )][Property] public float MuLong { get; set; } = 1.2f; // longitudinal friction coefficient
	[Group( "Tires" )][Property] public float MuLat { get; set; } = 1.4f;  // lateral friction coefficient

	[Group( "Controls" )][Property] public bool UsePlayerInput { get; set; } = true;
	[Group( "Controls" )][Property, Range( -1f, 1f )] public float Throttle { get; set; } = 0f; // -1..1 (reverse..forward)
	[Group( "Controls" )][Property, Range( 0f, 1f )] public float Brake { get; set; } = 0f;     // 0..1
	[Group( "Controls" )][Property, Range( -1f, 1f )] public float Steer { get; set; } = 0f;     // -1..1 (left..right)
	[Group( "Controls" )][Property] public bool Handbrake { get; set; } = false;

	[Group( "Drive" )][Property] public bool AllWheelDrive { get; set; } = false; // else RWD
	[Group( "Drive" )][Property] public float EngineForce { get; set; } = 8000f;  // N @ full throttle per powered wheel
	[Group( "Drive" )][Property] public float BrakeForce { get; set; } = 12000f;  // N per wheel @ full brake
	[Group( "Drive" )][Property] public float MaxSteerAngle { get; set; } = 32f;  // deg
	[Group( "Drive" )][Property] public float SteerSpeed { get; set; } = 7f;      // how fast wheels reach target angle

	[Group( "Aero" )][Property] public float DownforceCoef { get; set; } = 0.65f; // N per (m/s)^2

	[Property] public bool IsMoving { get; private set; } = false;

	// ---------- Seats ----------
	[Property] public int OccupantLimit { get; set; } = 5;
	[Property] public Dictionary<int, Character> Occupants { get; set; } = new(); // 1=Driver, 2=Gunner, 3.. passengers

	// cached
	private float _steerAngle; // current front-wheel angle
	private readonly Wheel[] _wheels = new Wheel[4];

	private struct Wheel
	{
		public Vector3 LocalPos;    // relative to body origin (meters)
		public bool Steer;          // steering wheel?
		public bool Drive;          // powered wheel?
		public float LastLength;    // for damper velocity
		public bool Grounded;
		public Vector3 Contact;
		public Vector3 Normal;
		public float Load;          // normal load (N)
	}

	protected override void OnEnabled()
	{
		AudioMap ??= Scene.GetAllComponents<AudioMap>().FirstOrDefault();
		Board ??= Scene.GetAllComponents<Board>().FirstOrDefault();
		Occupancy ??= Scene.GetAllComponents<OccupancyMap>().FirstOrDefault();

		// Rigidbody setup
		Body ??= GameObject.GetComponent<Rigidbody>() ?? GameObject.AddComponent<Rigidbody>();
		Body.LinearDamping = LinearDamping;
		Body.AngularDamping = AngularDamping;
		Body.Gravity = true;

		// Try to shift COM (API name may differ; adjust if needed)
		Body.MassCenterOverride = new Vector3( 0f, 0f, 0f );
		Body.MassOverride = Mass;

		SetupWheels();
		AutoTuneDrive(10);
		//AutoTuneSuspension();
		Registry.Register( this );
	}

	protected override void OnDisabled()
	{
		Registry.Unregister( this );
	}

	// Arrange 4 wheels around the origin; car faces +X
	private void SetupWheels()
	{
		float halfWB = WheelBase * 0.5f;
		float halfTR = TrackWidth * 0.5f;

		// Front Left (y = +left), Front Right (y = -right)
		_wheels[0] = new Wheel { LocalPos = new Vector3( +halfWB, +halfTR, -0.0f ), Steer = true, Drive = AllWheelDrive };
		_wheels[1] = new Wheel { LocalPos = new Vector3( +halfWB, -halfTR, -0.0f ), Steer = true, Drive = AllWheelDrive };
		// Rear Left / Right (RWD by default)
		_wheels[2] = new Wheel { LocalPos = new Vector3( -halfWB, +halfTR, -0.0f ), Steer = false, Drive = true };
		_wheels[3] = new Wheel { LocalPos = new Vector3( -halfWB, -halfTR, -0.0f ), Steer = false, Drive = true };

		for ( int i = 0; i < 4; i++ ) _wheels[i].LastLength = RestLength;
	}

	// Read keyboard if desired (W/S throttle, A/D steer, Space brake)
	protected override void OnUpdate()
	{
		if ( !UsePlayerInput ) return;

		float t = 0f;
		t += Input.Down( "Forward" ) ? 1f : 0f;
		t -= Input.Down( "Backward" ) ? 1f : 0f;
		Throttle = MathX.Clamp( t, -1f, 1f );

		float s = 0f;
		s -= Input.Down( "Left" ) ? 1f : 0f;
		s += Input.Down( "Right" ) ? 1f : 0f;
		Steer = MathX.Clamp( s, -1f, 1f );

		Brake = Input.Down( "Jump" ) ? 1f : 0f;          // space -> brake
		Handbrake = Input.Pressed( "Duck" ) || Input.Down( "Duck" ); // ctrl -> handbrake toggle/hold

		// simple fuel burn by throttle
		if ( IsOperational && CurrentFuel > 0f )
		{
			CurrentFuel = MathF.Max( 0f, CurrentFuel - BurnRateAtFullThrottle * MathF.Abs( Throttle ) * Time.Delta );
			if ( CurrentFuel <= 0f ) IsOperational = false;
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( !IsOperational || Body == null ) return;

		// Smooth steering toward target
		float target = MaxSteerAngle * MathX.Clamp( Steer, -1f, 1f );
		_steerAngle = MathX.Lerp( _steerAngle, target, 1f - MathF.Exp( -SteerSpeed * Time.Delta ) );

		var up = GameObject.WorldRotation.Up;
		var fwd = GameObject.WorldRotation.Forward.WithZ( 0f ).Normal;   // drive on the ground plane
		var right = GameObject.WorldRotation.Right;

		// Downforce ~ v^2
		float speed = Body.Velocity.WithZ( 0f ).Length;
		Vector3 aero = -up * (DownforceCoef * speed * speed);
		Body.ApplyForce( aero );

		// each wheel
		IsMoving = false;
		for ( int i = 0; i < 4; i++ )
		{
			ref var w = ref _wheels[i];

			// world-space wheel location above ground, cast downward
			// local start above the wheel anchor (Z is the suspension axis in local space)
			// Start ABOVE the max possible ride height so we never start under the ground
			float maxTravel = RestLength + MaxCompression + WheelRadius + 0.10f;
			Vector3 localStart = w.LocalPos + new Vector3( 0f, 0f, maxTravel );

			// local -> world
			Vector3 wp = GameObject.WorldPosition + (GameObject.WorldRotation * localStart);
			Vector3 down = -up;

			// Cast farther than max travel, no restrictive tag filter
			float castLen = maxTravel + 2f; // a little extra
			Vector3 castEnd = wp + down * castLen;

			var tr = Scene.Trace
				.Ray( wp, castEnd )
				.IgnoreGameObject(GameObject)          // don’t hit your own vehicle
				.Run();

			w.Grounded = tr.Hit;

			// DEBUG: visualize
			DebugOverlay.Line( new Line( wp, castEnd ), w.Grounded ? Color.Green : Color.Red, 0.15f );
			if ( !tr.Hit )
			{
				// Extra debug: show the wheel start point and label which wheel
				DebugOverlay.Sphere( new Sphere(wp, 3f), Color.Red, 0.15f );
				DebugOverlay.Text( wp, $"MISS {i}",  0.15f, color: Color.White );
				w.LastLength = RestLength; // airborne fallback
				continue;
			}

			

			// Contact normal (ensure it points "out" of the ground)
			Vector3 n = tr.Normal.Normal;
			if ( n.z < 0f ) n = -n;

			// Depth along normal from ray start to contact (more robust on slopes)
			float along = Vector3.Dot( wp - tr.EndPosition, n );

			// Suspension length excluding wheel radius, clamped to travel
			float length = Math.Clamp( along - WheelRadius, 0f, RestLength + MaxCompression );

			// Compression positive when shorter than rest
			float comp = (RestLength - length);

			// Spring & damper (damper opposes change of length)
			float springForce = comp * SpringStrength;

			// Velocity of the contact point along the suspension axis
			Vector3 vPoint = Body.GetVelocityAtPoint( tr.EndPosition );
			float dLdt = -Vector3.Dot( vPoint, n ); // +ve when compressing
			float damperForce = dLdt * DamperStrength;

			// Normal load (no suction)
			float normalForce = MathF.Max( 0f, springForce + damperForce );

			// Optional safety clamp to avoid explosions on extreme frames:
			// normalForce = MathF.Min( normalForce, (Mass * 9.81f) * 5f / 4f );

			Body.ApplyForceAt( n * normalForce, tr.EndPosition );

			// ---- tire basis in the contact plane ----

			// Your approximate chassis forward (already computed above): 'fwd'
			// and 'right' are chassis axes. Build a steered approximate forward:
			float steerRad = MathX.DegreeToRadian( w.Steer ? _steerAngle : 0f );
			Vector3 approxFwd = (fwd * MathF.Cos( steerRad ) + right * MathF.Sin( steerRad )).Normal;

			// Project onto the contact plane so there’s ZERO vertical component
			Vector3 wheelFwd = (approxFwd - n * Vector3.Dot( approxFwd, n )).Normal;
			Vector3 wheelLat = Vector3.Cross( n, wheelFwd ).Normal;

			// Slip velocities (purely tangential)
			vPoint = Body.GetVelocityAtPoint( tr.EndPosition );
			float vLong = Vector3.Dot( vPoint, wheelFwd );
			float vLat = Vector3.Dot( vPoint, wheelLat );

			// Drive / brake
			bool powered = w.Drive;
			float driveSign = MathF.Sign( Throttle );
			float driveMag = MathF.Abs( Throttle );
			float engineF = powered && CurrentFuel > 0f ? (EngineForce * driveMag) : 0f;

			float brakeF = BrakeForce * MathX.Clamp( Brake, 0f, 1f );
			if ( Handbrake && !w.Steer ) brakeF *= 1.5f;

			// Friction limits from load
			float maxLong = MuLong * normalForce;
			float maxLat = MuLat * normalForce;

			// Longitudinal force: engine minus brake opposing motion
			float longForce = 0f;
			if ( MathF.Abs( vLong ) > 0.2f ) longForce -= MathF.Sign( vLong ) * brakeF;   // oppose motion
			else longForce -= driveSign * brakeF * 0.5f;      // oppose throttle at crawl
			longForce += engineF * driveSign;
			longForce = MathX.Clamp( longForce, -maxLong, +maxLong );

			// Lateral force opposes slip (simple linear model)
			float cornerStiffness = 8000f; // tweakable
			float latForce = MathX.Clamp( -vLat * cornerStiffness, -maxLat, +maxLat );

			// Apply in-plane only (no lift)
			Vector3 tireForce = wheelFwd * longForce + wheelLat * latForce;
			Body.ApplyForceAt( tireForce, tr.EndPosition );

			// bookkeeping
			w.LastLength = length;
			w.Contact = tr.EndPosition;
			w.Normal = n;
			w.Load = normalForce;
			if ( tireForce.LengthSquared > 1f ) IsMoving = true;

			if ( i == 2 )
			{
				/*Log.Info(
					$"T={Throttle:F2} Br={Brake:F2} HB={Handbrake} " +
					$"Grounded={w.Grounded} Load={w.Load:F0} vLong={vLong:F2} " +
					$"engineF={(w.Drive && CurrentFuel > 0 ? EngineForce * MathF.Abs( Throttle ) : 0):F0} " +
					$"longF={longForce:F0}" );*/
			}
			if ( Throttle > 0.5f ) Body.ApplyForce( GameObject.WorldRotation.Forward * 30000f );
			DebugOverlay.Line( tr.EndPosition, tr.EndPosition + wheelFwd * 0.6f, Color.Blue, 0.1f );
			DebugOverlay.Line( tr.EndPosition, tr.EndPosition + tireForce * (1f / 10000f), Color.Green, 0.1f ); // scaled
			//Log.Info( Body.Velocity );
		}
	}

	// ---------------------- Public placement / seats ----------------------

	/// Snap and claim footprint (board space). Car will settle onto physics terrain by gravity.
	public bool SetIndex( int centerIndex, bool honorReservations = true )
	{
		if ( Board == null || Occupancy == null ) return false;
		if ( !Board.IsValidIndex( centerIndex ) ) return false;

		if ( !Occupancy.TryClaimFootprintCentered( centerIndex, sizeX, sizeY, UnitID, honorReservations: true ) )
			return false;

		if ( CurrentIndex >= 0 && CurrentIndex != centerIndex )
			Occupancy.ReleaseFootprintCentered( CurrentIndex, sizeX, sizeY, UnitID );

		CurrentIndex = centerIndex;

		// place slightly above ground so suspension can settle
		var p = IndexToWorldCenter( centerIndex );
		GameObject.WorldPosition = p + Vector3.Up * (RestLength + WheelRadius + 0.05f);

		// face +X by default
		GameObject.WorldRotation = Rotation.FromYaw( 0f );

		return true;
	}

	public List<int> GetDoorIndices()
	{
		var result = new List<int>( 4 );
		if ( Board == null || CurrentIndex < 0 ) return result;

		Board.FromIndex( CurrentIndex, out int cx, out int cy, out int cz );
		GetFootprintBoundsCentered( cx, cy, sizeX, sizeY, out int minX, out int minY, out int maxX, out int maxY );

		int midX = minX + (sizeX - 1) / 2;
		int midY = minY + (sizeY - 1) / 2;

		if ( Board.IsInBounds( midX, minY - 1 ) ) result.Add( Board.Index( midX, minY - 1, cz ) ); // N
		if ( Board.IsInBounds( midX, maxY + 1 ) ) result.Add( Board.Index( midX, maxY + 1, cz ) ); // S
		if ( Board.IsInBounds( minX - 1, midY ) ) result.Add( Board.Index( minX - 1, midY, cz ) ); // W
		if ( Board.IsInBounds( maxX + 1, midY ) ) result.Add( Board.Index( maxX + 1, midY, cz ) ); // E
		return result;
	}

	private void GetFootprintBoundsCentered( int cx, int cy, int sx, int sy,
		out int minX, out int minY, out int maxX, out int maxY )
	{
		int halfX = (sx - 1) / 2;
		int halfY = (sy - 1) / 2;
		minX = cx - halfX;
		minY = cy - halfY;
		maxX = minX + sx - 1;
		maxY = minY + sy - 1;
	}

	private Vector3 IndexToWorldCenter( int idx )
	{
		Board.FromIndex( idx, out int x, out int y, out int z );
		float ts = GameConstants.Map.TILESIZE;
		return new Vector3( x * ts + ts * 0.5f, y * ts + ts * 0.5f, z * GameConstants.Map.LAYERHEIGHT );
	}

	// ---------------------- Fuel / util ----------------------
	public void Refuel( float amount )
	{
		if ( amount <= 0f ) return;
		CurrentFuel = MathF.Min( FuelCapacity, CurrentFuel + amount );
		IsOperational = CurrentFuel > 0f && Health > 0;
	}

	public bool IsAdjacent( Character c )
	{
		if ( c == null || Occupancy == null ) return false;
		return Occupancy.IsIndexAdjacentToFootprintCentered( c.CurrentIndex, CurrentIndex, sizeX, sizeY );
	}

	public bool CanCharacterEnter( Character c )
	{
		if ( !IsOperational ) return false;
		if ( Occupants.Count >= OccupantLimit ) return false;
		return IsAdjacent( c );
	}


	void AutoTuneDrive( float targetAccel = 3.0f )
	{
		int driveWheels = AllWheelDrive ? 4 : 2;
		EngineForce = (Mass * targetAccel) / MathF.Max( 1, driveWheels ) * 1.2f;

		float g = GetG();
		BrakeForce = (Mass * g) / MathF.Max( 1, driveWheels );
	}

	void AutoTuneSuspension()
	{
		float g = GetG();
		int wheels = 4;
		float targetPerWheel = (Mass * g) / wheels;

		float desiredCompression = MathF.Max( 0.05f, RestLength * 0.5f ); // ~50% of rest

		SpringStrength = targetPerWheel / desiredCompression;
		float mPerWheel = Mass / wheels;
		DamperStrength = 2f * MathF.Sqrt( SpringStrength * mPerWheel );

		// Safety clamps so nothing goes crazy if units mismatch
		SpringStrength = Math.Clamp( SpringStrength, 10_000f, 150_000f );
		DamperStrength = Math.Clamp( DamperStrength, 2_000f, 30_000f );
	}

	float GetG()
	{

		float g = Scene.PhysicsWorld.Gravity.z;

		return g;
	}


	// ---------------------- Registry ----------------------
	public static class Registry
	{
		private static readonly Dictionary<int, BaseVehicle> _byUnitId = new();

		public static bool TryGetByUnitId( int unitId, out BaseVehicle v )
			=> _byUnitId.TryGetValue( unitId, out v );

		public static void Register( BaseVehicle v )
		{
			if ( v == null ) return;
			if ( _byUnitId.TryGetValue( v.UnitID, out var existing ) && existing != v )
				Log.Warning( $"[VehicleRegistry] Duplicate UnitID {v.UnitID} for vehicles '{existing?.VehicleName}' and '{v.VehicleName}'." );
			_byUnitId[v.UnitID] = v;
		}

		public static void Unregister( BaseVehicle v )
		{
			if ( v == null ) return;
			if ( _byUnitId.TryGetValue( v.UnitID, out var cur ) && ReferenceEquals( cur, v ) )
				_byUnitId.Remove( v.UnitID );
		}
	}
}

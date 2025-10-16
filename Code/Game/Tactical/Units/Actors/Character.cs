using Sandbox;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public class Character : Component
{
	// ---------- Supporting Components ----------
	[Group( "Supporting Components" )][Property] public Board Board { get; set; }
	[Group( "Supporting Components" )][Property] public FogOfWar fogOfWar { get; set; }
	[Group( "Supporting Components" )][Property] public AudioMap AudioMap { get; set; }
	[Group( "Supporting Components" )][Property] public OccupancyMap Occupancy { get; set; }
	[Group( "Supporting Components" )][Property] public SkinnedModelRenderer ModelRenderer { get; set; }

	[Property] public BaseVehicle AdjacentVehicle;

	// ---------- Identity / Team ----------
	public int unitID = 0;               // legacy
	[Property] public int UnitId;        // unique in Occupancy
	[Property] public UnitTeam Team { get; set; } = UnitTeam.Player;

	// ---------- Combat / Stats ----------
	[Group( "Combat Values" )][Property] public int Health = 100;
	[Group( "Combat Values" )][Property] public int MaxHealth = 100;
	[Group( "Combat Values" )][Property] public int Panic = 0;     // 0..100
	[Group( "Combat Values" )][Property] public int Aim = 0;       // 0..10
	[Group( "Combat Values" )][Property] public int TimeUnits = 0;
	[Group( "Combat Values" )][Property] public int MaxTimeUnits = 0;
	[Group( "Combat Values" )][Property] public int VisibleRange = 10;
	[Group( "Combat Values" )][Property] public int FOV { get; set; } = 145;
	[Group( "Combat Values" )][Property] public int VisionRadius { get; set; } = 20;

	// ---------- Inventory ----------
	[Group( "Inventory" )][Property] public Weapon Weapon { get; set; }

	// ---------- Movement ----------
	[Group( "Navigation" )][Property] public int CurrentIndex = -1;
	[Group( "Navigation" )][Property] public int DestIndex { get; set; } = -1;
	[Group( "Navigation" )][Property] public Vector3 DestAngle { get; set; }
	[Group( "Navigation" )][Property] public Rotation TargetRotation { get; set; }
	[Group( "Navigation" )][Property] public Vector3 Forward;

	[Property] public bool IsBeingAttacked = false;

	[Group( "Sound" )][Property] SoundHandle hurtHandle = null;
	[Group( "Sound" )][Property] SoundHandle moveHandle = null;

	public int CostPerTile = 4;
	private int CostPerTurn = 2;
	private int CostPerShot = 3;
	private int CostPerReload = 6;

	// Runtime flags
	[Property] public bool IsMoving = false;
	public bool Turning = false;
	[Property] public bool Tasked = false;

	// ---------- Lifecycle ----------
	protected override void OnEnabled()
	{
		Forward = GameObject.WorldRotation.Forward.WithZ( 0 ).Normal;
		Board ??= Scene.GetAllComponents<Board>().FirstOrDefault();
		fogOfWar ??= Scene.GetAllComponents<FogOfWar>().FirstOrDefault();
		AudioMap ??= Scene.GetAllComponents<AudioMap>().FirstOrDefault();
		Occupancy ??= Scene.GetAllComponents<OccupancyMap>().FirstOrDefault();

		// snap to nearest tile center, claim, and trace-snap Z if we don't have an index yet
		if ( CurrentIndex < 0 && Board != null && Board.TryWorldToIndex( GameObject.WorldPosition, out var idx ) )
		{
			CurrentIndex = idx;
			TryClaim( idx );
			SetPositionTrace( Board ); // <-- NEW: use trace for Z immediately
		}
	}

	protected override void OnUpdate()
	{
		ModelRenderer ??= GameObject.GetComponent<SkinnedModelRenderer>();
	}

	public OrderQueue GetOrderQueue()
	{
		var oq = GameObject.Components.Get<OrderQueue>();
		if ( oq == null )
		{
			oq = GameObject.AddComponent<OrderQueue>();
		}
		return oq;
	}

	// ---------- Soldier → Unit ----------
	public void SetAttributes(Soldier soldier)
	{
		if ( soldier == null ) return;
		Health = soldier.Health;
		MaxHealth = soldier.MaxHealth;
		TimeUnits = soldier.TimeUnits;
		MaxTimeUnits = soldier.MaxTimeUnits;
		Panic = soldier.Panic;
		Aim = soldier.Aim;
		VisibleRange = soldier.VisibleRange;
	}

	// ---------- Index <-> World ----------
	private Vector3 IndexToWorldXYCenter( int idx )
	{
		Board.FromIndex( idx, out int x, out int y, out int z );
		float ts = GameConstants.Map.TILESIZE;
		return new Vector3(
			x * ts + ts * 0.5f,
			y * ts + ts * 0.5f,
			z * GameConstants.Map.LAYERHEIGHT // base layer height only; Z will be snapped by trace
		);
	}

	// ---------- Occupancy wrappers ----------
	public bool TryClaim( int idx )
	{
		if ( Occupancy == null )
		{
			Log.Info( "Occupancy null" ); return true;
		}
		return Occupancy.TryClaim( idx, UnitId );
	}
	public void Release( int idx )
	{
		if ( Occupancy == null || idx < 0 ) return;
		Occupancy.Release( idx, UnitId );
	}
	public bool IsBlockedByOther( int idx )
	{
		if ( Occupancy == null ) return false;
		int who = Occupancy.Get( idx ); // -1 empty, else unitId
		return who >= 0 && who != UnitId;
	}

	// ---------- Facing / movement (world) ----------
	public async Task Face( Vector3 start, Vector3 end, float duration )
	{
		if ( Turning ) return;

		var direction = end - start;
		if ( direction.Length < 0.01f ) return;

		Turning = true;

		Rotation fromRot = WorldRotation;
		Rotation toRot = Rotation.LookAt( direction.Normal, Vector3.Up );

		float elapsed = 0f;
		while ( elapsed < duration )
		{
			elapsed += Time.Delta;
			float t = Math.Clamp( elapsed / MathF.Max( 0.00001f, duration ), 0f, 1f );
			WorldRotation = Rotation.Slerp( fromRot, toRot, t );
			await Task.FrameEnd();
		}

		WorldRotation = toRot;
		Turning = false;

		Forward = GameObject.WorldRotation.Forward.WithZ( 0 ).Normal;
		MaybeRefreshVis();
	}

	// ---------- Public movement (index-based) ----------
	

	public async Task FaceAsync( Vector3 lookAt, float maxDuration = 0.25f )
	{
		if ( Turning || TimeUnits <= CostPerTurn ) return;

		Vector3 dir = (lookAt - GameObject.WorldPosition).WithZ( 0f ).Normal;
		if ( dir.Length < 0.001f ) return;

		Rotation a = GameObject.WorldRotation;
		Rotation b = Rotation.LookAt( dir, Vector3.Up );

		float elapsed = 0f;
		Turning = true;
		try
		{
			while ( elapsed < maxDuration )
			{
				elapsed += Time.Delta;
				float t = Math.Clamp( elapsed / MathF.Max( 0.0001f, maxDuration ), 0f, 1f );
				GameObject.WorldRotation = Rotation.Slerp( a, b, t );
				await Task.FrameEnd();
			}
			GameObject.WorldRotation = b;
			Forward = GameObject.WorldRotation.Forward.WithZ( 0f ).Normal;
		}
		finally
		{
			MaybeRefreshVis();
			Turning = false;
		}
	}

	// ---------- TU ----------
	public void DeductTUs( int amount )
	{
		if ( amount <= 0 ) return;
		TimeUnits = Math.Clamp( TimeUnits - amount, 0, MaxTimeUnits );
	}

	// ---------- Shooting (index-based) ----------
	public bool shooting = false;

	public async void ShootIndex( int targetIdx )
	{
		if ( Weapon == null || shooting ) { return; }
		if ( TimeUnits < CostPerShot && !shooting ) { Log.Warning( "Not enough Time Units to shoot." ); return; }
		DeductTUs( Weapon.TUCost );
		shooting = true;
		await FaceIndexAsync( targetIdx );

		Weapon.Shoot( CurrentIndex, targetIdx, Aim, Panic, ModelRenderer );
		shooting = false;

		
	}

	public void ShootAt( Vector3 worldPos )
	{
		if ( Board == null || !Board.TryWorldToIndex( worldPos, out var idx ) ) return;
		ShootIndex( idx );
	}

	public void Reload()
	{
		if ( Weapon == null ) return;

		if ( Weapon.CurrentAmmo < Weapon.MaxAmmo )
		{
			Weapon.Reload();
			DeductTUs( CostPerReload );
		}
	}

	// ---------- Damage / death ----------
	public void Hurt( int amount )
	{
		if ( amount <= 0 ) return;
		Health = Math.Clamp( Health - amount, 0, MaxHealth );

		if ( Health <= 0 )
		{
			Kill();
		}
		else
		{
			Log.Info( $"{GameObject.Name} took {amount} damage. Remaining health: {Health}/{MaxHealth}" );

			if ( Team == UnitTeam.Player )
			{
				if ( hurtHandle == null || !hurtHandle.IsPlaying )
					hurtHandle = Sound.Play( "sound/characters/sam/radio/hurt_sam.sound" );
			}
		}
	}

	public void Kill()
	{
		Log.Info( $"{GameObject.Name} has been killed!" );

		hurtHandle?.Stop();
		moveHandle?.Stop();

		IsMoving = false;
		Turning = false;
		Tasked = false;

		var bm = BattleMaster.Instance;
		bm?.PlayerUnitsList?.Remove( GameObject );
		bm?.OpposingUnitsList?.Remove( GameObject );

		ReleaseAllClaims();

		GameObject.Destroy();
	}

	private void ReleaseAllClaims()
	{
		if ( CurrentIndex >= 0 ) Release( CurrentIndex );
		if ( DestIndex >= 0 && DestIndex != CurrentIndex ) Release( DestIndex );

		if ( Board != null && Board.TryWorldToIndex( WorldPosition, out var under ) )
			Release( under );

		CurrentIndex = -1;
		DestIndex = -1;
	}

	private int _lastFovIndex = int.MinValue;
	private float _lastFovYaw = float.NaN;

	public void MaybeRefreshVis()
	{
		if ( fogOfWar == null || Team == UnitTeam.AI ) return;

		if ( CurrentIndex != _lastFovIndex )
		{
			_lastFovIndex = CurrentIndex;
			fogOfWar.RefreshForMovingUnit( this );
			return;
		}

		var yaw = GameObject.WorldRotation.Yaw();
		if ( float.IsNaN( _lastFovYaw ) || MathF.Abs( MathX.DeltaDegrees( _lastFovYaw, yaw ) ) > 12f )
		{
			_lastFovYaw = yaw;
			fogOfWar.RefreshForMovingUnit( this );
		}
	}

	// ---------- Spawning / placement ----------
	public void SetIndex( int idx, bool snap = true )
	{
		if ( Board == null || !Board.IsValidIndex( idx ) ) return;

		if ( CurrentIndex >= 0 ) Release( CurrentIndex );

		CurrentIndex = idx;
		TryClaim( idx );

		if ( snap )
		{
			SetPositionTrace( Board ); // <-- NEW trace-based snapping
		}

		MaybeRefreshVis();
	}

	// legacy shim (for older callsites)
	public void SetTile( int x, int y, int z )
	{
		if ( Board == null || !Board.IsInBounds( x, y ) ) return;
		SetIndex( Board.Index( x, y, z ) );
	}

	/// <summary>
	/// Kept for compatibility; now just defers to trace-based placement.
	/// If you still want heightmap as a fallback, pass it through.
	/// </summary>
	public void SetPosition( HeightClassMap heightMap, Board board )
	{
		SetPositionTrace( board, heightMap );
	}

	/// <summary>
	/// New: snap to ground by vertical trace at the tile center.
	/// If trace misses, falls back to layer base Z or optional heightmap.
	/// </summary>
	public void SetPositionTrace( Board board, HeightClassMap optionalHeightMap = null, float up = 2048f, float down = 4096f, float standOff = 0f )
	{
		if ( board == null || CurrentIndex < 0 ) return;

		// XY + base layer Z
		var baseCenter = IndexToWorldXYCenter( CurrentIndex );
		float baseZ = baseCenter.z;

		// Try trace first
		if ( SnapZByTrace( baseCenter.WithZ( baseZ ), up, down, out var snapped ) )
		{
			GameObject.WorldPosition = snapped + Vector3.Up * standOff;
		}
		else if ( optionalHeightMap != null )
		{
			// Heightmap fallback if provided
			board.FromIndex( CurrentIndex, out int x, out int y, out int z );
			float ts = GameConstants.Map.TILESIZE;
			float hz = optionalHeightMap.GetHeightMeters( x, y );
			GameObject.WorldPosition = new Vector3(
				x * ts + ts * 0.5f,
				y * ts + ts * 0.5f,
				z * GameConstants.Map.LAYERHEIGHT + hz + standOff
			);
		}
		else
		{
			// Last resort: just use base layer Z
			GameObject.WorldPosition = baseCenter + Vector3.Up * standOff;
		}

		// Try to (re)claim the tile under our final feet
		if ( !TryClaim( CurrentIndex ) )
		{
			// Optional warning; can be noisy
			// Log.Warning( $"Failed to claim index {CurrentIndex} after trace placement." );
		}

		MaybeRefreshVis();
	}

	/// <summary>
	/// Shoots a ray straight down from (xy + up) to (xy - down) and returns the hit position.
	/// </summary>
	private bool SnapZByTrace( Vector3 centerAtBaseZ, float up, float down, out Vector3 hitPos )
	{
		var start = centerAtBaseZ + Vector3.Up * MathF.Abs( up );
		var end = centerAtBaseZ - Vector3.Up * MathF.Abs( down );

		// Build a permissive trace: ignore self and typical unit tags; hit both static & dynamic geometry.
		var tr = Scene.Trace
			.Ray( start, end )
			.IgnoreGameObject( GameObject )
			.WithoutTags( "character", "unit", "player" )
			.Run();

		if ( tr.Hit )
		{
			hitPos = tr.HitPosition;
			return true;
		}

		hitPos = default;
		return false;
	}

	/// <summary>
	/// Convenience: face toward a board index.
	/// </summary>
	public Task FaceIndexAsync( int index, float maxDuration = 0.25f )
	{
		if ( Board == null || !Board.IsValidIndex( index ) )
			return Task.CompletedTask;

		Board.FromIndex( index, out int x, out int y, out int z );
		float ts = GameConstants.Map.TILESIZE;
		var world = new Vector3(
			x * ts + ts * 0.5f,
			y * ts + ts * 0.5f,
			z * GameConstants.Map.LAYERHEIGHT
		);

		MaybeRefreshVis();
		return FaceAsync( world, maxDuration );
	}

	// ---------- Vehicle adjacency (unchanged) ----------
	[Button]
	public bool TryGetAdjacentVehicle( out BaseVehicle vehicle )
	{
		vehicle = null;

		if ( Board == null || Occupancy == null ) return false;
		if ( CurrentIndex < 0 ) return false;

		Board.FromIndex( CurrentIndex, out int x, out int y, out int z );

		static bool InBounds( Board b, int xx, int yy ) => (uint)xx < (uint)b.Width && (uint)yy < (uint)b.Length;

		Span<(int dx, int dy)> dirs = stackalloc (int dx, int dy)[]
		{
			( 1, 0), (-1, 0), (0, 1), (0,-1)
		};

		foreach ( var (dx, dy) in dirs )
		{
			int nx = x + dx, ny = y + dy;
			if ( !InBounds( Board, nx, ny ) ) continue;

			int nIdx = Board.Index( nx, ny, z );

			if ( !Occupancy.TryGet( nIdx, out int unitId ) || unitId < 0 )
				continue;

			if ( !BaseVehicle.Registry.TryGetByUnitId( unitId, out var veh ) || veh == null )
				continue;

			if ( Occupancy.IsIndexAdjacentToFootprintCentered( CurrentIndex, veh.CurrentIndex, veh.sizeX, veh.sizeY ) )
			{
				vehicle = veh;
				AdjacentVehicle = veh;
				Log.Info( "Im Adjacent!" );
				return true;
			}
		}

		return false;
	}
}

using Sandbox;
using System;
using System.Threading.Tasks;

class M249 : Weapon
{
	[Property] public MuzzleFlash MuzzleFlash { get; set; }

	
	public int ShotsPerAction = 60;

	protected override void OnEnabled()
	{
	
	}

	/// <summary>
	/// Fire a burst from originIndex toward destIndex. muzzleWorld is the muzzle position in world space.
	/// </summary>

	public override async Task Shoot( int originIndex, int destIndex, int aim, int panic, SkinnedModelRenderer muzzleAnim )
	{
		if(Shooting  )
		{
			return;
		}
		if ( Board?.Data == null )
		{
			Log.Warning( "[M249] No board/data." );
			return;
		}

		if ( CurrentAmmo <= 0 )
		{
			Log.Warning( $"{Name} is out of ammo!" );
			return;
		}

		// one muzzle flash & sound for the burst
		Shooting = true;
		Audio?.EmitAt( SoundClass, WorldPosition );
		MuzzleFlash?.StartShoot();


		for ( int i = 0; i < ShotsPerAction; i++ )
		{
			if ( CurrentAmmo <= 0 ) break;

			// choose final impact index (may be the same as destIndex, or a nearby scatter)
			int impactIndex = ChooseTargetIndex( destIndex, aim, panic );
			if ( impactIndex < 0 || !Board.IsValidIndex( impactIndex ) )
				impactIndex = destIndex;

			// Spawn a bullet
			var go = new GameObject( $"{Name} Bullet" );
			var bullet = go.AddComponent<Bullet>();
			Vector3 start = GameObject.WorldPosition + Vector3.Forward * 5f; // simple muzzle offset
			Vector3 end = Board.IndexToWorldCenter( impactIndex ) + Vector3.Up * 30f;

			bullet.Board = Board;                  // REQUIRED for grid tests
			bullet.Occupancy = Occupancy;              // so unit hits work
			bullet.ShooterId = OwnerUnit?.UnitId ?? -1;
			bullet.Damage = Damage;
			bullet.Speed = 1500f;

			// world endpoints
			bullet.StartPos = start;
			bullet.EndPos = end; // slight lift

			CurrentAmmo--;

			// light machine-gun pacing; tune as you like
			await Task.Delay( 30 );
		}

		MuzzleFlash?.StopShoot();
		Shooting = false;
		// optional: stop "fire" anim immediately after the burst (or let your anim graph decay it)

	}

	// ----------------------------------------------------------------
	// Scatter selection in *index space* (replaces ChooseTargetTile).
	// ----------------------------------------------------------------
	private int ChooseTargetIndex( int targetIndex, int aim, int panic )
	{
		// Base accuracy + panic penalty
		float baseAcc = Math.Clamp( aim / 10f, 0f, 10f ); // Aim 10 -> 1.0
		float effAcc = Math.Clamp( baseAcc * (1f - (panic / 100f)), 0.05f, 0.95f );
		float roll = Game.Random.Float();

		if ( roll <= effAcc )
			return targetIndex; // direct hit

		// Miss: bias scatter radius by how bad the shot is & panic
		float missSeverity = 1f - effAcc;
		int maxScatter = Math.Clamp( (int)(missSeverity * 3f + panic / 25f), 1, 4 );

		// try a few nearby offsets
		Board.FromIndex( targetIndex, out int tx, out int ty, out int tz );
		for ( int tries = 0; tries < 10; tries++ )
		{
			int dx = Game.Random.Int( -maxScatter, maxScatter );
			int dy = Game.Random.Int( -maxScatter, maxScatter );

			// bias toward smaller offsets
			if ( Game.Random.Float() < 0.5f )
			{
				dx = (int)Math.Round( dx * Game.Random.Float( 0.4f, 1f ) );
				dy = (int)Math.Round( dy * Game.Random.Float( 0.4f, 1f ) );
			}

			int nx = tx + dx, ny = ty + dy;
			if ( !Board.IsInBounds( nx, ny ) ) continue;

			int ni = Board.Index( nx, ny, tz );

			// optional: avoid shooting your own tile
			if ( OwnerUnit != null && ni == OwnerUnit.CurrentIndex ) continue;

			return ni;
		}

		return targetIndex; // fallback
	}
}

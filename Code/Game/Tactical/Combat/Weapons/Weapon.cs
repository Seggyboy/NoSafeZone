using System;
using System.Threading.Tasks;
using Sandbox;

public class Weapon : Component
{
	// Scene deps
	[Property] public Board Board { get; set; }
	[Property] public OccupancyMap Occupancy { get; set; }
	[Property] public AudioMap Audio { get; set; }

	// Owner
	[Property] public Character OwnerUnit { get; set; }

	// Weapon data
	[Property] public AudioMap.SoundClass SoundClass { get; set; } = AudioMap.SoundClass.Carbine556;
	public string Name { get; set; } = "Default Weapon";
	public int Damage { get; set; } = 35;
	public int AccurateRange { get; set; } = 5;
	public int MaxRange { get; set; } = 10;
	[Property] public int TUCost { get; set; } = 3;

	[Property] public int MaxAmmo { get; set; } = 30;
	[Property] public int CurrentAmmo { get; set; } = 30;

	public string ModelPath { get; set; } = "models/weapons/shittygun.vmdl";

	// Quick test hooks (indices, not tiles)
	[Property] public int TestOriginIndex { get; set; } = -1;
	[Property] public int TestTargetIndex { get; set; } = -1;

	public SkinnedModelRenderer ModelRenderer { get; private set; }

	protected override void OnAwake()
	{
		//ModelRenderer = GameObject.AddComponent<SkinnedModelRenderer>();
	}

	protected override void OnEnabled()
	{
		
	}

	protected override void OnUpdate()
	{
		// Hot-swap audio map if needed
		if ( Audio == null ) Audio = Scene.GetAllComponents<AudioMap>().FirstOrDefault();

		ModelRenderer = GameObject.GetComponent<SkinnedModelRenderer>();
		Board ??= Scene.GetAllComponents<Board>().FirstOrDefault();
		Occupancy ??= Scene.GetAllComponents<OccupancyMap>().FirstOrDefault();
		Audio ??= Scene.GetAllComponents<AudioMap>().FirstOrDefault();
		OwnerUnit ??= GetComponentInParent<Character>();
	}

	// ===================== Public API =====================

	/// <summary>
	/// Fire from an origin index at a desired destination index.
	/// Handles scatter and grid linecast to compute real impact.
	/// </summary>
	/// 
	
	public bool Shooting { get; set; } = false;
	public virtual async Task Shoot( int originIndex, int destIndex, int aim, int panic, SkinnedModelRenderer muzzleAnim = null )
	{
		if ( Board?.Data == null || Shooting ) return;
		if ( CurrentAmmo <= 0 ) return;
		if ( originIndex < 0 || destIndex < 0 || originIndex == destIndex ) return;
		Shooting = true;
		// Scatter target selection
		int chosenTarget = ChooseTargetIndex( destIndex, aim, panic );

		// Compute actual impact along the line (walls/doors/vision + optional unit)
		int impactIndex = LinecastImpact( originIndex, chosenTarget, hitUnits: true );

		// World endpoints
		Vector3 start = GameObject.WorldPosition + Vector3.Forward * 5f; // simple muzzle offset
		Vector3 end = Board.IndexToWorldCenter( impactIndex ) + Vector3.Up * 30f;

		var go = new GameObject( $"{Name} Bullet" );
		var bullet = go.AddComponent<Bullet>();
		bullet.Board = Board;
		bullet.Occupancy = Occupancy;          // so unit hits work
		bullet.ShooterId = OwnerUnit?.UnitId ?? -1;
		bullet.Damage = Damage;

		bullet.StartPos = WorldPosition;      // your muzzle
		bullet.EndPos = end;      // from your linecast or chosen target
		bullet.Speed = 1500f;

		// Fire muzzle anim + sound
		muzzleAnim ??= ModelRenderer;
		muzzleAnim?.Set( "fire", true );
		Audio?.EmitAt( SoundClass, WorldPosition );

		CurrentAmmo--;

		// Optional: apply damage immediately if you want hitscan results right now.
		// (If Bullet.OnHit handles damage, you can skip this.)
		if ( Occupancy != null && Occupancy.TryGet( impactIndex, out int unitId ) && unitId >= 0 )
		{
			var victim = FindCharacterByUnitId( unitId );
			victim?.Hurt( Damage );
		}

		Shooting = false;
	}

	

	// ===================== Target Selection =====================

	private int ChooseTargetIndex( int targetIndex, int aim, int panic )
	{
		if ( !Board.IsValidIndex( targetIndex ) ) return targetIndex;

		// base accuracy (clamped)
		float baseAcc = Math.Clamp( aim / 10f, 0f, 10f );        // map Aim 0..100 → 0..10
		float acc = Math.Clamp( baseAcc * (1f - (panic / 100f)), 0.05f, 0.95f );
		if ( Game.Random.Float() <= acc ) return targetIndex; // direct hit

		// Scatter near target
		Board.FromIndex( targetIndex, out int tx, out int ty, out int tz );
		float missSeverity = 1f - acc;
		int maxScatter = Math.Clamp( (int)(missSeverity * 3 + panic / 25f), 1, 4 );

		for ( int i = 0; i < 10; i++ )
		{
			int dx = Game.Random.Int( -maxScatter, maxScatter );
			int dy = Game.Random.Int( -maxScatter, maxScatter );

			// bias toward center
			if ( Game.Random.Float() < 0.5f )
			{
				dx = (int)Math.Round( dx * Game.Random.Float( 0.4f, 1f ) );
				dy = (int)Math.Round( dy * Game.Random.Float( 0.4f, 1f ) );
			}

			int nx = tx + dx, ny = ty + dy;
			if ( !Board.IsInBounds( nx, ny ) ) continue;

			int ni = Board.Index( nx, ny, tz );
			if ( OwnerUnit != null && ni == OwnerUnit.CurrentIndex ) continue;

			return ni;
		}

		return targetIndex; // fallback
	}

	// ===================== Grid Linecast (impact) =====================

	/// <summary>
	/// Marches from start → end over tiles (Bresenham), returning the first index that blocks the shot.
	/// Treats walls (unless door), BlocksVision tiles, and (optionally) occupied tiles as blocking.
	/// Returns end if no blocker found.
	/// </summary>
	private int LinecastImpact( int startIdx, int endIdx, bool hitUnits )
	{
		var bd = Board.Data;
		Board.FromIndex( startIdx, out int sx, out int sy, out int sz );
		Board.FromIndex( endIdx, out int ex, out int ey, out int ez );
		if ( sz != ez ) ez = sz; // keep single-layer for now

		int x = sx, y = sy;
		int dx = Math.Abs( ex - sx );
		int dy = Math.Abs( ey - sy );
		int sxStep = (sx < ex) ? 1 : -1;
		int syStep = (sy < ey) ? 1 : -1;
		int err = dx - dy;

		int prevIdx = startIdx;
		while ( true )
		{
			int curIdx = Board.Index( x, y, sz );

			// Skip the very first tile (start)
			if ( curIdx != startIdx )
			{
				// Edge wall between prev → cur blocks unless through a door
				if ( CrossEdgeBlocked( bd, prevIdx, curIdx ) )
					return prevIdx; // impact occurs just before the wall

				// Tile itself blocks vision (e.g., solid wall volume)
				ref readonly TileData td = ref bd.RefAtIndex( curIdx );
				if ( td.HasFlag( TileFlags.BlocksVision ) || td.HasFlag( TileFlags.Wall ) && !td.HasFlag( TileFlags.Door ) )
					return curIdx;

				// Unit hit?
				if ( hitUnits && Occupancy != null && Occupancy.IsBlocked( curIdx ) )
					return curIdx;
			}

			if ( curIdx == endIdx ) break;

			int e2 = 2 * err;
			if ( e2 > -dy ) { err -= dy; x += sxStep; }
			if ( e2 < dx ) { err += dx; y += syStep; }

			prevIdx = curIdx;
		}

		return endIdx;
	}

	/// <summary>
	/// True if moving from A→B crosses a blocking edge (NESW walls) without a door.
	/// </summary>
	private static bool CrossEdgeBlocked( BoardData bd, int aIdx, int bIdx )
	{
		ref readonly TileData a = ref bd.RefAtIndex( aIdx );
		ref readonly TileData b = ref bd.RefAtIndex( bIdx );

		// Doors on either side permit crossing
		if ( a.HasFlag( TileFlags.Door ) || b.HasFlag( TileFlags.Door ) ) return false;

		bd.FromIndex( aIdx, out int ax, out int ay, out _ );
		bd.FromIndex( bIdx, out int bx, out int by, out _ );
		int dx = Math.Clamp( bx - ax, -1, 1 );
		int dy = Math.Clamp( by - ay, -1, 1 );

		// Orthogonal edge walls
		if ( dx == 1 && (b.HasFlag( TileFlags.WestWall ) || a.HasFlag( TileFlags.EastWall )) ) return true;
		if ( dx == -1 && (b.HasFlag( TileFlags.EastWall ) || a.HasFlag( TileFlags.WestWall )) ) return true;
		if ( dy == 1 && (b.HasFlag( TileFlags.SouthWall ) || a.HasFlag( TileFlags.NorthWall )) ) return true;
		if ( dy == -1 && (b.HasFlag( TileFlags.NorthWall ) || a.HasFlag( TileFlags.SouthWall )) ) return true;

		// Diagonals: require both orthogonal legs to be passable; if either leg is walled, treat as blocked
		if ( dx != 0 && dy != 0 )
		{
			int legX = bd.Index( ax + dx, ay, 0 );
			int legY = bd.Index( ax, ay + dy, 0 );
			if ( CrossEdgeBlocked( bd, aIdx, legX ) ) return true;
			if ( CrossEdgeBlocked( bd, aIdx, legY ) ) return true;
		}
		return false;
	}

	// ===================== Utilities =====================

	private Character FindCharacterByUnitId( int unitId )
	{
		// Replace with your UnitDirectory if you have one
		foreach ( var c in Scene.GetAllComponents<Character>() )
			if ( c.UnitId == unitId ) return c;
		return null;
	}

	public void Reload()
	{
		// Reset ammo to max
		CurrentAmmo = MaxAmmo;
	}
}

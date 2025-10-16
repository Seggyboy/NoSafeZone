using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Sandbox;

public sealed class AudioMap : Component
{
	[Property] public Board board { get; set; }

	// ===== Grid data =====
	public int Width, Length, Height;
	public float[] Data;      // current
	private float[] scratch;  // double-buffer

	// ===== Tuning defaults (per-turn) =====
	const float BASE_DIFF = 0f;
	const float BASE_DECAY = 0.134f;

	// ===== Sound catalog =====
	public enum SoundClass
	{
		SuppressedPistol,
		Pistol9mm,
		Carbine556,
		MachineGun556,
		Rifle762,
		Shotgun,
		Explosion,
		Footstep,
		VehicleIdle,
		VehicleMove
	}

	struct SoundProfile
	{
		public float Strength;     // initial S at r=0
		public int Radius;         // max radius written by AddImpulse
		public int InstantSteps;   // diffusion “whoomp” steps immediately
		public float InstantDiff;  // diffusion used during whoomp
		public float InstantDecay; // decay used during whoomp
		public float PerTurnDiff;  // per-turn diffusion override (0 = use BASE)
		public float PerTurnDecay; // per-turn decay override (0 = use BASE)
		public bool IsSustained;   // emit every turn (vehicle, etc.)
	}

	// Optional: map SoundClass → .sound file
	static readonly Dictionary<SoundClass, string> SoundPaths = new()
	{
		[SoundClass.SuppressedPistol] = "sound/weapons/suppressedpistol.sound",
		[SoundClass.Pistol9mm] = "sound/weapons/pistol9mm.sound",
		[SoundClass.Carbine556] = "sound/weapons/m4a1gunshot.sound",
		[SoundClass.Rifle762] = "sound/weapons/rifle762.sound",
		[SoundClass.MachineGun556] = "sound/weapons/m249-burst.sound",
		[SoundClass.Shotgun] = "sound/weapons/shotgun.sound",
		[SoundClass.Explosion] = "sound/weapons/explosion.sound",
		[SoundClass.Footstep] = "sound/footsteps/footsteps_small.sound",
		[SoundClass.VehicleIdle] = "sound/vehicles/idle.sound",
		[SoundClass.VehicleMove] = "sound/vehicles/move.sound"
	};

	static readonly Dictionary<SoundClass, SoundProfile> Profiles = new()
	{
		// Weapons (one-shot)
		[SoundClass.SuppressedPistol] = new() { Strength = 12, Radius = 9, InstantSteps = 2, InstantDiff = 0.30f, InstantDecay = 0.05f, PerTurnDiff = 0.08f, PerTurnDecay = 0.30f, IsSustained = false },
		[SoundClass.Pistol9mm] = new() { Strength = 30, Radius = 16, InstantSteps = 3, InstantDiff = 0.40f, InstantDecay = 0.10f, PerTurnDiff = 0.10f, PerTurnDecay = 0.25f, IsSustained = false },
		[SoundClass.Carbine556] = new() { Strength = 75, Radius = 40, InstantSteps = 4, InstantDiff = 0.45f, InstantDecay = 0.10f, PerTurnDiff = 0.10f, PerTurnDecay = 0.25f, IsSustained = false },
		[SoundClass.Rifle762] = new() { Strength = 95, Radius = 40, InstantSteps = 4, InstantDiff = 0.45f, InstantDecay = 0.10f, PerTurnDiff = 0.10f, PerTurnDecay = 0.25f, IsSustained = false },
		[SoundClass.Shotgun] = new() { Strength = 50, Radius = 18, InstantSteps = 3, InstantDiff = 0.40f, InstantDecay = 0.10f, PerTurnDiff = 0.10f, PerTurnDecay = 0.25f, IsSustained = false },
		[SoundClass.Explosion] = new() { Strength = 120, Radius = 40, InstantSteps = 6, InstantDiff = 0.55f, InstantDecay = 0.05f, PerTurnDiff = 0.08f, PerTurnDecay = 0.35f, IsSustained = false },
		[SoundClass.MachineGun556] = new() { Strength = 100, Radius = 40, InstantSteps = 4, InstantDiff = 0.45f, InstantDecay = 0.10f, PerTurnDiff = 0.10f, PerTurnDecay = 0.25f, IsSustained = false },

		// Movement (small, frequent)
		[SoundClass.Footstep] = new() { Strength = 0, Radius = 0, InstantSteps = 1, InstantDiff = 0.25f, InstantDecay = 0.15f, PerTurnDiff = 0.08f, PerTurnDecay = 0.30f, IsSustained = false },

		// Vehicles (sustained per turn; scale by throttle/speed)
		[SoundClass.VehicleIdle] = new() { Strength = 10, Radius = 14, InstantSteps = 0, InstantDiff = 0f, InstantDecay = 0f, PerTurnDiff = 0.10f, PerTurnDecay = 0.22f, IsSustained = true },
		[SoundClass.VehicleMove] = new() { Strength = 24, Radius = 20, InstantSteps = 0, InstantDiff = 0f, InstantDecay = 0f, PerTurnDiff = 0.10f, PerTurnDecay = 0.22f, IsSustained = true },
	};

	// ===== Sustained emitters (e.g., vehicles) =====
	private readonly List<SustainedEmitter> _sustained = new();
	private struct SustainedEmitter
	{
		public SoundClass Class;
		public Func<(int x, int y, int z)> TileProvider; // where it is now
		public float Intensity; // 0..1 multiplier (idle vs revving)
	}

	// ===================== Lifecycle =====================

	public void Initialize( int width, int length, int height = 1 )
	{
		Width = width; Length = length; Height = Math.Max( 1, height );
		int total = width * length * Height;
		Data = new float[total];
		scratch = new float[total];

		TacticalEvents.PlayerFinishedTurnEvent += AdvanceTurn;
		TacticalEvents.AIFinishedTurnEvent += AdvanceTurn;
	}

	protected override void OnStart()
	{
		// Auto-size from Board if not initialized explicitly
		if ( (Data == null || scratch == null) && board != null && board.Data != null )
			Initialize( board.Width, board.Length, board.Height );
	}

	protected override void OnDisabled()
	{
		TacticalEvents.PlayerFinishedTurnEvent -= AdvanceTurn;
		TacticalEvents.AIFinishedTurnEvent -= AdvanceTurn;
	}

	// ===================== Public API =====================

	// One-shot events (weapons, single footsteps) — grid coordinates
	public void EmitAt( SoundClass sc, int x, int y, int z, float strengthScale = 1f )
	{
		if ( !Profiles.TryGetValue( sc, out var p ) ) return;
		if ( !InBounds( x, y, z ) ) return;

		// 1) imprint
		AddImpulseRadius( x, y, z, p.Strength * strengthScale, p.Radius );

		// 2) optional instant spread (“whoomp”)
		if ( p.InstantSteps > 0 )
			SpreadInstant( p.InstantSteps, p.InstantDiff, p.InstantDecay );

		// 3) play audible sound at world position
		if ( SoundPaths.TryGetValue( sc, out var soundPath ) )
		{
			var wpos = IndexToCenterWorld( Index( x, y, z ) );
			Sound.Play( soundPath, wpos );
		}
	}

	// Convenience — world position
	public void EmitAt( SoundClass sc, Vector3 worldPos, float strengthScale = 1f )
	{
		if ( board == null || !board.TryWorldToIndex( worldPos, out var idx ) ) return;
		board.FromIndex( idx, out int x, out int y, out int z );
		EmitAt( sc, x, y, z, strengthScale ); // plays audio inside the int overload
	}

	// Register/Remove sustained (vehicle) sources
	public int RegisterSustained( SoundClass sc, Func<(int x, int y, int z)> tileProvider, float intensity = 1f )
	{
		if ( !Profiles.TryGetValue( sc, out var p ) || !p.IsSustained ) return -1;
		_sustained.Add( new SustainedEmitter { Class = sc, TileProvider = tileProvider, Intensity = intensity } );
		return _sustained.Count - 1; // handle
	}
	public void UpdateSustained( int handle, float newIntensity )
	{
		if ( (uint)handle >= (uint)_sustained.Count ) return;
		var se = _sustained[handle]; se.Intensity = newIntensity; _sustained[handle] = se;
	}
	public void UnregisterSustained( int handle )
	{
		if ( (uint)handle < (uint)_sustained.Count ) _sustained[handle] = default;
	}

	// Call once per TURN
	public void AdvanceTurn()
	{
		// 1) Emit sustained sources for this turn
		foreach ( var se in _sustained )
		{
			if ( !Profiles.TryGetValue( se.Class, out var p ) ) continue;
			if ( se.TileProvider == null ) continue;
			var (x, y, z) = se.TileProvider();
			if ( !InBounds( x, y, z ) ) continue;
			AddImpulseRadius( x, y, z, p.Strength * MathF.Max( 0f, se.Intensity ), p.Radius );
		}

		// 2) Diffuse & decay field
		DiffuseAndDecay( BASE_DIFF, BASE_DECAY );
	}

	// ===================== Internals =====================

	public void SpreadInstant( int substeps, float diffusionPerTurn, float decayPerTurn )
	{
		if ( substeps <= 0 ) return;
		float d = 0f;                     // no decay during instant spread
		float k = diffusionPerTurn / substeps;

		for ( int s = 0; s < substeps; s++ )
			DiffuseAndDecay( k, d );
	}

	public void AddImpulseRadius( int cx, int cy, int cz, float strength, int radius )
	{
		int minX = Math.Max( 0, cx - radius ), maxX = Math.Min( Width - 1, cx + radius );
		int minY = Math.Max( 0, cy - radius ), maxY = Math.Min( Length - 1, cy + radius );
		int r2 = radius * radius;

		for ( int y = minY; y <= maxY; y++ )
		{
			int dy = y - cy; int dy2 = dy * dy;
			for ( int x = minX; x <= maxX; x++ )
			{
				int dx = x - cx; int d2 = dx * dx + dy2;
				if ( d2 > r2 ) continue;

				float r = MathF.Sqrt( d2 );
				float falloff = 1f / (1f + r);

				int i = Index( x, y, cz );
				Data[i] += strength * falloff;
			}
		}
	}

	public void DiffuseAndDecay( float diffusion = BASE_DIFF, float decay = BASE_DECAY )
	{
		for ( int z = 0; z < Height; z++ )
		{
			for ( int y = 0; y < Length; y++ )
			{
				for ( int x = 0; x < Width; x++ )
				{
					int i = Index( x, y, z );
					float center = Data[i];

					float sum = 0f; int n = 0;
					if ( x > 0 ) { sum += Data[i - 1]; n++; }
					if ( x < Width - 1 ) { sum += Data[i + 1]; n++; }
					if ( y > 0 ) { sum += Data[i - Width]; n++; }
					if ( y < Length - 1 ) { sum += Data[i + Width]; n++; }

					float neighborAvg = n > 0 ? sum / n : center;
					float diffused = center + diffusion * (neighborAvg - center);
					float decayed = diffused * (1f - decay);
					scratch[i] = decayed;
				}
			}
		}
		(Data, scratch) = (scratch, Data);
	}

	// ===== Debug heatmap (data-driven) =====
	[Property] public bool DebugAudioHeatmap = false;
	[Property] public float DebugUpdateInterval = 0.1f;
	TimeSince _sinceDebug;

	protected override void OnUpdate()
	{
		if ( !DebugAudioHeatmap || Data == null ) return;
		if ( _sinceDebug < DebugUpdateInterval ) return;
		_sinceDebug = 0;

		int total = Data.Length;
		if ( total == 0 ) return;

		// find peak for normalization
		float max = 1e-6f;
		for ( int i = 0; i < total; i++ ) if ( Data[i] > max ) max = Data[i];

		float ts = GameConstants.Map.TILESIZE;
		float zLift = 8f;

		for ( int z = 0; z < Height; z++ )
			for ( int y = 0; y < Length; y++ )
				for ( int x = 0; x < Width; x++ )
				{
					int i = Index( x, y, z );
					float t = Data[i] / max;              // 0..1

					// Skip near-zero to reduce clutter (optional)
					if ( t < 0.02f ) continue;

					Vector3 center = new( (x + 0.5f) * ts, (y + 0.5f) * ts, zLift + 50f );
					Vector3 half = new( ts * 0.45f, ts * 0.45f, 1f );
					var box = new BBox( center - half, center + half );

					var col = HeatColor( t ).WithAlpha( MathX.Lerp( 0.2f, 0.9f, t ) ); // stronger alpha for hot tiles

					DebugOverlay.Box( box, col, duration: 0.5f ); // duration 0 = one frame
				}
	}

		static readonly Color[] HeatStops = new[]
	{
		new Color(0.08f, 0.12f, 0.70f), // deep blue
		new Color(0.00f, 0.75f, 1.00f), // cyan
		new Color(0.10f, 0.90f, 0.10f), // green
		new Color(1.00f, 0.95f, 0.10f), // yellow
		new Color(1.00f, 0.55f, 0.00f), // orange
		new Color(0.95f, 0.05f, 0.05f)  // red
	};

	static Color HeatColor( float t )
	{
		t = Math.Clamp( t, 0f, 1f );

		// Optional: make low values more visible
		t = MathF.Pow( t, 0.6f ); // gamma

		float f = t * (HeatStops.Length - 1);
		int i = Math.Clamp( (int)f, 0, HeatStops.Length - 2 );
		float u = f - i;

		// linear blend between two stops
		return Color.Lerp( HeatStops[i], HeatStops[i + 1], u );
	}

	// ===== Helpers =====

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private int Index( int x, int y, int z ) => x + y * Width + z * (Width * Length);

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool InBounds( int x, int y, int z )
	{
		return (uint)x < (uint)Width && (uint)y < (uint)Length && (uint)z < (uint)Height;
	}

	private Vector3 IndexToCenterWorld( int idx )
	{
		int strideZ = Width * Length;
		int z = idx / strideZ;
		int rem = idx - z * strideZ;
		int y = rem / Width;
		int x = rem - y * Width;

		float ts = GameConstants.Map.TILESIZE;
		float hz = GameConstants.Map.LAYERHEIGHT;
		return new Vector3( (x + 0.5f) * ts, (y + 0.5f) * ts, z * hz );
	}

	private static Color Heat( float t )
	{
		t = MathX.Clamp( t, 0f, 1f );
		if ( t < 0.5f ) { float k = t / 0.5f; return new Color( 0f, k, 1f ); }
		else { float k = (t - 0.5f) / 0.5f; return new Color( 1f, 1f - k, 0f ); }
	}
}

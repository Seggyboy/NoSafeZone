using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sandbox;

//
// ========================= VisibilityMap =========================
// - Symmetric shadow casting (edge-aware) with fog memory
// - Touch-sets for O(Δ) clears
// - EndFrame raises event only when something changed
//
public sealed class VisibilityMap : Component
{
	[Property] public Board Board { get; set; }

	// ---- VisibilityMap fields (add) ----
	[Property] public float UnitsPerMeter { get; set; } = 39.3700787f; // 1 m -> inches
	[Property] public float SpotterEyeHeightUnits { get; set; } = 70f; // ~1.78 m in *inches*


	// If your HeightClassMap already returns meters, keep UseVisualHeight=true.
	// If it returns “levels”, keep UseVisualHeight=false and provide MetersPerLevel.


	public int Width, Length, Height = 1;

	// --- Public renderer-facing buffers (compat) ---
	public bool[] VisibleNow;      // this-frame visibility
	public byte[] SeenEver;        // fog memory (0..255)
	public byte[] Opaque;          // 0=open, 255=solid volume (smoke/foliage/etc)

	// --- Edge visibility (N,E,S,W bits per cell) ---
	public uint[] EdgeVisNow;      // N=1<<0, E=1<<1, S=1<<2, W=1<<3
	public uint[] EdgeSeenEver;

	// --- Internal touched sets (for O(Δ) clears) ---
	private int[] _touchedVis = Array.Empty<int>();
	private int _touchedVisCount = 0;

	private int[] _touchedEdges = Array.Empty<int>();
	private int _touchedEdgesCount = 0;

	private ushort[] _touchStampVis;
	private ushort[] _touchStampEdge;
	private ushort _frameId;

	// Opacity presets
	public const byte OPAQUE_NONE = 0;
	public const byte OPAQUE_TREE = 80;
	public const byte OPAQUE_WINDOW = 120;
	public const byte OPAQUE_FENCE = 200;
	public const byte OPAQUE_WALL = 255;

	[Property] public byte VolumeBlockThreshold = OPAQUE_FENCE;

	// Keep false for max perf; set true for tighter per-cell cone checks
	[Property] public bool AccurateFOVPerCell { get; set; } = false;

	// Edge bits
	private static uint EdgeBitN => 1u << 0;
	private static uint EdgeBitE => 1u << 1;
	private static uint EdgeBitS => 1u << 2;
	private static uint EdgeBitW => 1u << 3;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public int Idx( int x, int y, int z ) => x + y * Width + z * (Width * Length);

	// --- Height/terrain inputs ---
	[Property] public HeightClassMap HeightMap { get; set; }

	// Height scaling to match your visuals (same scale you used for edges/colliders)
	[Property] public bool UseVisualHeight { get; set; } = false;
	[Property] public float VisualLevelLift { get; set; } = 1f; // e.g. 0.25 if visuals use 0.25m/level

	// Eye height of units (meters above tile top)
	[Property] public float SpotterEyeHeight { get; set; } = 1.6f;

	// Tolerance so tiny bumps don’t occlude (tangent of a few degrees)
	[Property] public float HeightEpsilonTan { get; set; } = 0.03f; // ~1.7°

	// ===== Debug drawing for FOV =====
	[Property] public bool DebugDrawFOV { get; set; } = false;
	[Property] public int DebugMaxLinesPerFrame { get; set; } = 1500;
	[Property] public float DebugLineSeconds { get; set; } = 0.05f;
	[Property] public int DebugSampleStride { get; set; } = 1;      // 1 = draw every tile, 2 = every other, etc.
	[Property] public bool DebugAnnotateAngles { get; set; } = false;
	[Property] public int DebugUnitFilterId { get; set; } = -1;     // -1 = all, else only this UnitId

	private int _dbgLines;

	// World center at top of tile (matches your height usage)
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private Vector3 WorldCenterTop( int x, int y, int z, float ts )
	{
		return new Vector3( (x + 0.5f) * ts, (y + 0.5f) * ts, TileTopWorldZ( x, y, z ) );
	}


	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private float TileTopWorldOffset( int x, int y )
	{
		if ( HeightMap == null ) return 0f;

		x = Math.Clamp( x, 0, Width - 1 );
		y = Math.Clamp( y, 0, Length - 1 );

		float meters = UseVisualHeight
			? HeightMap.GetHeightMeters( x, y )
			: HeightMap.GetHeightClass( x, y ) * HeightMap.MetersPerLevel;

		// Convert meters -> world units (inches) and apply your visual lift:
		return meters * UnitsPerMeter * VisualLevelLift;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private float TileTopWorldZ( int x, int y, int z )
	{
		// LAYERHEIGHT must also be in world units (inches)
		return z * GameConstants.Map.LAYERHEIGHT + TileTopWorldOffset( x, y );
	}


	protected override void OnStart() => EnsureInitialized();

	private void EnsureInitialized()
	{
		if ( Board == null ) return;

		Width = Board.Width;
		Length = Board.Length;
		Height = Math.Max( 1, Board.Height );
		int total = Width * Length * Height;

		if ( VisibleNow == null || VisibleNow.Length != total )
		{
			VisibleNow = new bool[total];
			SeenEver = new byte[total];
			Opaque = new byte[total];
			EdgeVisNow = new uint[total];
			EdgeSeenEver = new uint[total];

			_touchStampVis = new ushort[total];
			_touchStampEdge = new ushort[total];

			EnsureTouchedCapacity( total );

			_touchedVisCount = 0;
			_touchedEdgesCount = 0;
			_frameId = 1;
		}
	}

	public void Initialize( int width, int length, int height = 1 )
	{
		Width = width; Length = length; Height = Math.Max( 1, height );
		int total = width * length * Height;

		VisibleNow = new bool[total];
		SeenEver = new byte[total];
		Opaque = new byte[total];
		EdgeVisNow = new uint[total];
		EdgeSeenEver = new uint[total];

		_touchStampVis = new ushort[total];
		_touchStampEdge = new ushort[total];

		EnsureTouchedCapacity( total );

		_touchedVisCount = 0;
		_touchedEdgesCount = 0;
		_frameId = 1;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void EnsureTouchedCapacity( int total )
	{
		int target = Math.Max( 4096, total + (total >> 3) ); // ~12.5% headroom
		if ( _touchedVis.Length < target ) _touchedVis = new int[target];
		if ( _touchedEdges.Length < target ) _touchedEdges = new int[target];
	}

	// --------- Frame lifecycle ----------
	public bool ChangedThisFrame { get; private set; }

	public void BeginFrame()
	{
		EnsureInitialized();
		ChangedThisFrame = false;

		// Clear only what was touched last frame
		for ( int k = 0; k < _touchedVisCount; k++ ) VisibleNow[_touchedVis[k]] = false;
		for ( int k = 0; k < _touchedEdgesCount; k++ ) EdgeVisNow[_touchedEdges[k]] = 0u;

		_touchedVisCount = 0;
		_touchedEdgesCount = 0;

		_dbgLines = 0; // <-- reset debug line budget

		unchecked { _frameId++; }
		if ( _frameId == 0 ) // extremely rare wrap; reset stamps
		{
			Array.Fill( _touchStampVis, (ushort)0 );
			Array.Fill( _touchStampEdge, (ushort)0 );
			_frameId = 1;
		}
	}

	public void EndFrame()
	{
		// Only tell the world if anything actually changed
		if ( ChangedThisFrame )
			TacticalEvents.RaiseVisibilityUpdated();
	}

	// ----------------------------------------------------------
	/// Build Opaque from board for volumetric blockers
	public void BuildOpaqueFromBoard()
	{
		EnsureInitialized();
		if ( Board?.Data == null || Opaque == null ) return;

		int total = Width * Length * Height;
		for ( int i = 0; i < total; i++ )
		{
			ref readonly TileData td = ref Board.Data.RefAtIndex( i );
			byte v = OPAQUE_NONE;
			// Example mappings (uncomment to use):
			// if (td.HasFlag(TileFlags.Foliage)) v = Math.Max(v, OPAQUE_TREE);
			// if (td.HasFlag(TileFlags.Smoke))   v = Math.Max(v, OPAQUE_FENCE);
			// if (td.HasFlag(TileFlags.Window))  v = Math.Max(v, OPAQUE_WINDOW);
			Opaque[i] = v;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public void SetOpaque( int x, int y, int z, byte v ) => Opaque[Idx( x, y, z )] = v;

	// ======================================================================
	// === Symmetric Shadow-Casting with edge-aware transparency ============
	// ======================================================================

	/// Budgeted rebuild. `stepBudget` counts "tiles visited".
	// ======================= RebuildForTeamBudgeted() call =======================

public int RebuildForTeamBudgeted( IReadOnlyList<Character> spotters, int currentTurn, int stepBudget )
{
	EnsureInitialized();
	if ( Board == null || spotters == null || spotters.Count == 0 || stepBudget <= 0 ) return 0;

	int visited = 0;
	float ts = GameConstants.Map.TILESIZE;

	for ( int si = 0; si < spotters.Count; si++ )
	{
		if ( visited >= stepBudget ) break;

		var u = spotters[si];
		if ( u == null || u.Health <= 0 ) continue;
		if ( u.CurrentIndex < 0 || !Board.IsValidIndex( u.CurrentIndex ) ) continue;

		Board.FromIndex( u.CurrentIndex, out int cx, out int cy, out int cz );
		int radius = Math.Max( 1, u.VisionRadius );

		// Facing gate
		var fwd = u.Forward.Normal;
		float cosHalf = (u.FOV >= 360) ? -1f : MathF.Cos( MathX.DegreeToRadian( u.FOV * 0.5f ) );

		// See your own cell
		MarkVisible( Idx( cx, cy, cz ) );
		visited++; if ( visited >= stepBudget ) break;

			// Eye height in *world units* (inches)
			// Eye height in *world units* (inches)
			float originEyeZ = TileTopWorldZ( cx, cy, cz ) + SpotterEyeHeightUnits;

			// World-space eye position (for debug rays)
			Vector3 eyePos = new Vector3(
				u.GameObject.WorldPosition.x,
				u.GameObject.WorldPosition.y,
				originEyeZ
			);

			bool debugThisUnit = DebugDrawFOV && (DebugUnitFilterId < 0 || u.UnitId == DebugUnitFilterId);

			// 8 octants
			for ( int oct = 0; oct < 8; oct++ )
			{
				CastLight(
					originX: cx, originY: cy, z: cz, radius: radius,
					row: 1, startSlope: 1f, endSlope: 0f, octant: oct,
					unit: u, cosHalfFov: cosHalf, fwd: fwd, tilesize: ts,
					originEyeZ: originEyeZ,               // keep for signature (even if unused in trace mode)
					eyePos: eyePos, debugDraw: debugThisUnit,
					tilesVisited: ref visited, budget: stepBudget
				);
				if ( visited >= stepBudget ) break;
			}

		}

		return visited;
}


	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private static void TransformOctant( int ox, int oy, int row, int col, int octant, out int tx, out int ty )
	{
		switch ( octant )
		{
			case 0: tx = ox + col; ty = oy - row; break; // N-NE
			case 1: tx = ox + row; ty = oy - col; break;
			case 2: tx = ox + row; ty = oy + col; break; // E-SE
			case 3: tx = ox + col; ty = oy + row; break;
			case 4: tx = ox - col; ty = oy + row; break; // S-SW
			case 5: tx = ox - row; ty = oy + col; break;
			case 6: tx = ox - row; ty = oy - col; break; // W-NW
			case 7: tx = ox - col; ty = oy - row; break;
			default: tx = ox; ty = oy; break;
		}
	}

	// ============================== CastLight() ==================================

	private void CastLight(
	int originX, int originY, int z, int radius,
	int row, float startSlope, float endSlope, int octant,
	Character unit, float cosHalfFov, Vector3 fwd, float tilesize,
	float originEyeZ,
	Vector3 eyePos, bool debugDraw,
	ref int tilesVisited, int budget )
	{
		if ( startSlope < endSlope ) return;
		if ( tilesVisited >= budget ) return;

		int r2 = radius * radius;
		bool limitFov = unit.FOV < 360;
		float oxw = unit.GameObject.WorldPosition.x;
		float oyw = unit.GameObject.WorldPosition.y;

		int prevTx = originX, prevTy = originY;

		for ( int i = row; i <= radius; i++ )
		{
			int dx = -i;
			bool blocked = false;
			float newStart = 0f;

			for ( ; dx <= 0; dx++ )
			{
				float lSlope = (dx - 0.5f) / (-(i) + 0.5f);
				float rSlope = (dx + 0.5f) / (-(i) - 0.5f);

				if ( rSlope > startSlope ) continue;
				if ( lSlope < endSlope ) break;

				int tx, ty;
				TransformOctant( originX, originY, i, dx, octant, out tx, out ty );

				// Bounds / radius
				if ( (uint)tx >= (uint)Width || (uint)ty >= (uint)Length ) continue;
				int ddx = tx - originX, ddy = ty - originY;
				if ( ddx * ddx + ddy * ddy > r2 ) continue;

				// FOV cone (cheap)
				if ( limitFov )
				{
					float cx = (tx + 0.5f) * tilesize - oxw;
					float cy = (ty + 0.5f) * tilesize - oyw;
					float invLen = MathF.ReciprocalSqrtEstimate( cx * cx + cy * cy + 1e-6f );
					float dot = (fwd.x * cx + fwd.y * cy) * invLen;
					if ( dot < cosHalfFov ) { prevTx = tx; prevTy = ty; continue; }
				}

				// Destination point: tile center top, lifted slightly so we don't “hit the floor” at the end.
				const float LoSTargetLiftUnits = 8f;  // tweak if needed
				const float LoSRadiusUnits = 0f;  // >0 to use a sphere trace
				Vector3 tileTop = WorldCenterTop( tx, ty, z, tilesize ) + Vector3.Up * LoSTargetLiftUnits;

				// Single physics trace decides LoS for this tile.
				bool losBlocked = PhysicsOccludes( eyePos, tileTop, unit.GameObject, LoSRadiusUnits );

				// Current tile visibility
				if ( !losBlocked )
				{
					MarkVisible( Idx( tx, ty, z ) );
					tilesVisited++; if ( tilesVisited >= budget ) return;
				}
				else
				{
					// Optional edge marking for debug/minimap styling
					MarkBlockingEdge( prevTx, prevTy, tx, ty, z );
				}

				// Sector logic: if this tile is blocked, it occludes the wedge beyond it.
				bool opaqueForSector = losBlocked;

				if ( blocked )
				{
					if ( opaqueForSector ) newStart = rSlope;
					else { blocked = false; startSlope = newStart; }
				}
				else if ( opaqueForSector && i < radius )
				{
					blocked = true;

					// Recurse into the newly blocked sub-wedge.
					CastLight(
						originX, originY, z, radius,
						i + 1, startSlope, lSlope, octant,
						unit, cosHalfFov, fwd, tilesize,
						originEyeZ,                  // same signature
						eyePos, debugDraw,
						ref tilesVisited, budget
						);

					newStart = rSlope;
				}

				// Debug rays
				if ( debugDraw && _dbgLines < DebugMaxLinesPerFrame )
				{
					bool sample = (DebugSampleStride <= 1)
							   || ((i % DebugSampleStride) == 0 && (Math.Abs( dx ) % DebugSampleStride) == 0);

					if ( sample )
					{
						Color col = losBlocked ? new Color( 1f, 0.6f, 0f ) : Color.Green; // orange = blocked, green = clear
						DebugOverlay.Line( new Line( eyePos, tileTop ), col, DebugLineSeconds );
						_dbgLines++;
					}
				}

				prevTx = tx; prevTy = ty;
			}

			if ( blocked ) break;
		}
	}





	/// Combine volumetric opacity + edge walls/doors/windows between parent->child.
	private void GetTransparencyFromParentStep( int px, int py, int cx, int cy, int z,
		out bool transparentInto, out bool hitHardEdge )
	{
		transparentInto = true;
		hitHardEdge = false;

		// 1) Edge between (px,py) and (cx,cy)
		if ( px != cx || py != cy )
		{
			if ( cx == px )
			{
				// moved N/S
				if ( BlocksEdgeNS( px, py, cx, cy, z ) ) { transparentInto = false; hitHardEdge = true; }
			}
			else if ( cy == py )
			{
				// moved E/W
				if ( BlocksEdgeEW( px, py, cx, cy, z ) ) { transparentInto = false; hitHardEdge = true; }
			}
			else
			{
				// Diagonal: require both orthogonal edges passable
				bool nsBlocked = BlocksEdgeNS( px, py, px, cy, z );
				bool ewBlocked = BlocksEdgeEW( px, py, cx, py, z );
				if ( nsBlocked || ewBlocked ) { transparentInto = false; hitHardEdge = true; }
			}
		}

		// 2) Volumetric inside destination
		if ( transparentInto )
		{
			int i = Idx( cx, cy, z );
			if ( Opaque[i] >= VolumeBlockThreshold )
				transparentInto = false;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void MarkBlockingEdge( int ax, int ay, int bx, int by, int z )
	{
		if ( ax == bx )
		{
			uint nearBit = (by > ay) ? EdgeBitN : EdgeBitS;
			uint farBit = (by > ay) ? EdgeBitS : EdgeBitN;
			MarkEdgeVisible( ax, ay, z, nearBit );
			if ( InBounds( bx, by ) ) MarkEdgeVisible( bx, by, z, farBit );
		}
		else if ( ay == by )
		{
			uint nearBit = (bx > ax) ? EdgeBitE : EdgeBitW;
			uint farBit = (bx > ax) ? EdgeBitW : EdgeBitE;
			MarkEdgeVisible( ax, ay, z, nearBit );
			if ( InBounds( bx, by ) ) MarkEdgeVisible( bx, by, z, farBit );
		}
		else
		{
			uint bitA = (by > ay) ? EdgeBitN : EdgeBitS;
			uint bitB = (bx > ax) ? EdgeBitE : EdgeBitW;
			MarkEdgeVisible( ax, ay, z, bitA );
			MarkEdgeVisible( ax, ay, z, bitB );
			if ( InBounds( bx, by ) )
			{
				MarkEdgeVisible( bx, by, z, OppositeBit( bitA ) );
				MarkEdgeVisible( bx, by, z, OppositeBit( bitB ) );
			}
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void MarkVisible( int i )
	{
		VisibleNow[i] = true;
		SeenEver[i] = 255;
		ChangedThisFrame = true;

		if ( _touchStampVis[i] != _frameId )
		{
			_touchStampVis[i] = _frameId;
			_touchedVis[_touchedVisCount++] = i;
		}
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void MarkEdgeVisible( int x, int y, int z, uint bit )
	{
		int i = Idx( x, y, z );
		EdgeVisNow[i] |= bit;
		EdgeSeenEver[i] |= bit;

		if ( _touchStampEdge[i] != _frameId )
		{
			_touchStampEdge[i] = _frameId;
			_touchedEdges[_touchedEdgesCount++] = i;
		}
	}

	private bool PhysicsOccludes( Vector3 from, Vector3 to, GameObject ignore, float radius = 0f )
	{
		var dist = (to - from).Length;

		var tb = Scene.Trace.Ray( from, to )
						.IgnoreGameObject( ignore );          // ignore the spotter (and its children via collider parenting)

		if ( radius > 0f ) tb = tb.Size( radius );

		// Optional: filter to your world geometry tags/layers, e.g.:
		// tb = tb.WithTag("world").WithoutTags("trigger", "unit");

		var tr = tb.Run();

		// Blocked only if we hit something strictly before the destination point
		return tr.Hit && tr.Distance < dist - 0.5f;  // small slack helps with endpoint grazing
	}

	// === Board edge tests (walls/doors/windows) ==============================
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool BlocksEdgeEW( int ax, int ay, int bx, int by, int z )
	{
		if ( !InBounds( ax, ay ) || !InBounds( bx, by ) ) return true;
		int aIdx = Idx( ax, ay, z ), bIdx = Idx( bx, by, z );
		ref readonly TileData a = ref Board.Data.RefAtIndex( aIdx );
		ref readonly TileData b = ref Board.Data.RefAtIndex( bIdx );

		bool eastStep = bx > ax;
		bool wall = eastStep
			? (a.HasFlag( TileFlags.EastWall ) || b.HasFlag( TileFlags.WestWall ))
			: (a.HasFlag( TileFlags.WestWall ) || b.HasFlag( TileFlags.EastWall ));
		if ( !wall ) return false;

		bool doorOpen = a.HasFlag( TileFlags.OpenDoor ) || b.HasFlag( TileFlags.OpenDoor );
		bool windowOpen = a.HasFlag( TileFlags.Window ) || b.HasFlag( TileFlags.Window ) ||
						  a.HasFlag( TileFlags.BrokenWindow ) || b.HasFlag( TileFlags.BrokenWindow );
		return !(doorOpen || windowOpen);
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool BlocksEdgeNS( int ax, int ay, int bx, int by, int z )
	{
		if ( !InBounds( ax, ay ) || !InBounds( bx, by ) ) return true;
		int aIdx = Idx( ax, ay, z ), bIdx = Idx( bx, by, z );
		ref readonly TileData a = ref Board.Data.RefAtIndex( aIdx );
		ref readonly TileData b = ref Board.Data.RefAtIndex( bIdx );

		bool north = by > ay;
		bool wall = north
			? (a.HasFlag( TileFlags.NorthWall ) || b.HasFlag( TileFlags.SouthWall ))
			: (a.HasFlag( TileFlags.SouthWall ) || b.HasFlag( TileFlags.NorthWall ));
		if ( !wall ) return false;

		bool doorOpen = a.HasFlag( TileFlags.OpenDoor ) || b.HasFlag( TileFlags.OpenDoor );
		bool windowOpen = a.HasFlag( TileFlags.Window ) || b.HasFlag( TileFlags.Window ) ||
						  a.HasFlag( TileFlags.BrokenWindow ) || b.HasFlag( TileFlags.BrokenWindow );
		return !(doorOpen || windowOpen);
	}

	// Optional fog memory fade
	public void DecayMemory( byte step = 6 )
	{
		if ( SeenEver == null || VisibleNow == null ) return;
		for ( int i = 0; i < SeenEver.Length; i++ )
			if ( !VisibleNow[i] && SeenEver[i] > 0 )
				SeenEver[i] = (byte)Math.Max( 0, SeenEver[i] - step );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private static uint OppositeBit( uint bit )
	{
		if ( bit == EdgeBitN ) return EdgeBitS;
		if ( bit == EdgeBitS ) return EdgeBitN;
		if ( bit == EdgeBitE ) return EdgeBitW;
		if ( bit == EdgeBitW ) return EdgeBitE;
		return 0u;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private bool InBounds( int x, int y ) => (uint)x < (uint)Width && (uint)y < (uint)Length;
}

//
// ===================== VisibilityScheduler =====================
// - Dedupe requests per frame
// - Skip Begin/End when there’s nothing to do
// - Only EndFrame (and event) when we actually changed something
//
public sealed class VisibilityScheduler : Component
{
	[Property] public VisibilityMap Vis { get; set; }

	// Budgets — tune per target frame time
	[Property] public int MaxUnitsPerFrame { get; set; } = 8;
	[Property] public int MaxStepsPerFrame { get; set; } = 60_000; // tile visits
	[Property] public bool DecayEachFrame { get; set; } = false;

	private readonly Queue<Character> _queue = new();
	private readonly HashSet<int> _queued = new(); // UnitId set

	public void RequestRefresh( Character unit )
	{
		if ( unit == null ) return;
		if ( _queued.Add( unit.UnitId ) ) _queue.Enqueue( unit );
	}

	protected override void OnUpdate()
	{
		if ( Vis == null ) return;
		if ( _queue.Count == 0 ) return; // nothing to do — skip frame entirely

		Vis.BeginFrame();

		int visitsLeft = MaxStepsPerFrame;
		int totalUsed = 0;
		var batch = new List<Character>( MaxUnitsPerFrame );

		while ( _queue.Count > 0 && visitsLeft > 0 )
		{
			batch.Clear();

			while ( _queue.Count > 0 && batch.Count < MaxUnitsPerFrame )
			{
				var u = _queue.Dequeue();
				_queued.Remove( u.UnitId ); // allow requeue next frame
											// Optional tiny filter: dead/invalid units
				if ( u != null && u.Health > 0 && u.CurrentIndex >= 0 )
					batch.Add( u );
			}

			if ( batch.Count == 0 ) break;

			int used = Vis.RebuildForTeamBudgeted( batch, currentTurn: 0, stepBudget: visitsLeft );
			visitsLeft -= used;
			totalUsed += used;
			if ( visitsLeft <= 0 ) break;
		}

		if ( totalUsed > 0 )
		{
			if ( DecayEachFrame ) Vis.DecayMemory(); // after we wrote VisibleNow[]
			Vis.EndFrame(); // raises event only if ChangedThisFrame
		}
		// else: no changes -> no EndFrame/event
	}

	// Returns true if something solid blocks the segment BEFORE the target point.
	

}

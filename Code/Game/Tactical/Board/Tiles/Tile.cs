using System;
using System.Runtime.CompilerServices;

[Flags]
public enum TileFlags : uint
{
	None = 0,
	Occupied = 1u << 0,
	FullCover = 1u << 1,
	HalfCover = 1u << 2,
	Road = 1u << 3,
	Selected = 1u << 4,
	TownCenter = 1u << 5,
	Generated = 1u << 6,
	Floor = 1u << 7,
	Door = 1u << 8,
	Wall = 1u << 9,
	Corner = 1u << 10,
	WestWall = 1u << 11,
	EastWall = 1u << 12,
	NorthWall = 1u << 13,
	SouthWall = 1u << 14,
	BlocksVision = 1u << 15,
	Explored = 1u << 16,
	Window = 1u << 17,
	BrokenWindow = 1u << 18,
	OpenDoor = 1u << 19,
	Hallway = 1u << 20,
	THallway = 1u << 21,
	CrossHallway = 1u << 22,
	OuterEdge = 1u << 23,
	ResidentialLot = 1u << 24,
	ShopLot = 1u << 25,
	WarehouseLot = 1u << 26,
	MilitaryLot = 1u << 27,
	BigTree = 1u << 28,
	Bush = 1u << 29,
	BigRock = 1u << 30,
	Forest = 1u << 31,

	// add more up to 32 safely in this uint
}

/// <summary>
/// Pure data for a single tile (no scene refs, no behavior).
/// Keep this small and POD-like. Store only traits needed by many systems.
/// </summary>
public struct TileData
{
	public TileFlags Flags;     // 4B: all per-tile booleans packed
	public byte MoveCost;       // 1B: 1 = normal, >1 = slow terrain
	public byte Reserved0;      // padding / future use
	public ushort RegionId;     // 2B: Voronoi/zone/biome id
	public ushort RoomId;       // 2B: room id (0 = none)
	public ushort BuildingId;   // 2B: building id (0 = none)
	public byte RegionType;   // 0=None, 1=Wilderness, 2=Town, 3=Commercial, 4=Industrial, 5=RestStop, 6=Military
							  // Total ~12 bytes. You can shrink/grow as you need.

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool HasFlag( TileFlags f ) => (Flags & f) != 0;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public void SetFlag( TileFlags f, bool value = true )
	{
		if ( value ) Flags |= f; else Flags &= ~f;
	}
}

/// <summary>
/// Data-only board that owns the flat LUT of tiles and indexing math.
/// </summary>
public sealed class BoardData
{
	public int Width;
	public int Length;
	public int Height;                 // layers (>=1)
	public TileData[] Tiles;           // size = W*L*H

	public BoardData( int width, int length, int height = 1 )
	{
		Width = width;
		Length = length;
		Height = Math.Max( 1, height );
		Tiles = new TileData[Width * Length * Height];
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public int Index( int x, int y, int z = 0 )
		=> x + y * Width + z * (Width * Length);

	public void FromIndex( int i, out int x, out int y, out int z )
	{
		int strideZ = Width * Length;
		z = i / strideZ;
		int rem = i - z * strideZ;
		y = rem / Width;
		x = rem - y * Width;
	}

	// Convenience refs (avoid copying structs)
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public ref TileData RefAt( int x, int y, int z = 0 )
		=> ref Tiles[Index( x, y, z )];

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public ref TileData RefAtIndex( int i )
		=> ref Tiles[i];
}

/// <summary>
/// Optional ergonomic handle so gameplay code can feel “objecty”
/// without allocating per-tile objects. This is just a tiny value.
/// </summary>
public readonly struct TileHandle
{
	public readonly BoardData BD;
	public readonly int Index;

	public TileHandle( BoardData bd, int index ) { BD = bd; Index = index; }

	public ref TileData Data => ref BD.RefAtIndex( Index );

	public int X { get { BD.FromIndex( Index, out var x, out _, out _ ); return x; } }
	public int Y { get { BD.FromIndex( Index, out _, out var y, out _ ); return y; } }
	public int Z { get { BD.FromIndex( Index, out _, out _, out var z ); return z; } }

	public bool IsValid => BD != null;               // <<< add this

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool HasFlag( TileFlags f ) => Data.HasFlag( f );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public void SetFlag( TileFlags f, bool v = true ) => Data.SetFlag( f, v );
}



/* =====================================================================================
   SYSTEMS TO (RE)CREATE NOW THAT TILE IS PURE DATA
   -------------------------------------------------------------------------------------
   The old Tile Component mixed data + scene refs + logic. Split that into small systems,
   each keyed by the tile LUT index (int). These are light, cache-friendly, and decoupled.

   1) Occupancy & Reservations (nav + combat blocking)
      - int[] UnitIdAt;   // -1 = empty, else UnitId
      - int[] ReservedBy; // -1 = none, else UnitId that planned this tile
      - API: IsOccupied(i), TryClaim(i, unitId), Release(i, unitId), IsReserved(i, byUnit), ReservePath(span<int>, unitId), ClearReservations(unitId)

   2) Visibility / Fog of War
      - Bitsets / byte arrays sized to W*L*H:
        * bool VisibleNow[i] (bitset)
        * byte SeenEver[i]
        * uint EdgeVisNow[i], EdgeSeenEver[i] (edge bits NESW = 1<<0..3)
      - Rebuild from "spotters", apply to rendering, but do NOT store on tiles.

   3) Rendering (chunk/streamer)
      - Spawns/destroys/toggles GameObjects ONLY for visible windows/chunks.
      - Reads TileData flags (e.g., Road, Wall, Door) and picks models/materials.
      - Holds references to per-tile renderers (if any) in a local structure.
      - No back-pointers into TileData.

   4) Unit State (per-unit, not per-tile)
      - Each unit stores: int UnitId, int TileIndex, maybe Team, AP, etc.
      - Movement updates: release old index in Occupancy, claim new index, update TileIndex.

   5) Pathfinding (A*)
      - Reads: TileData.Flags (walkability, walls, door rules), Occupancy (UnitIdAt/ReservedBy).
      - Returns a list of LUT indices (or TileHandle) for the path.
      - Optionally reserves the path (ReservedBy) for the mover.

   6) Combat / LOS / Cover
      - LOS ray/Bresenham over LUT; stop on (Flags & BlocksVision).
      - Cover queries read flags at defender tile or edge between shooter/target.
      - Target selection queries Occupancy and FOW.

   7) Region / Room / Building Registries
      - Keep BuildingDefinition/RoomType off tiles:
        * e.g., BuildingCatalog: Dictionary<int, BuildingDefinition>
        * e.g., RoomCatalog: array or dictionary of room metadata by RoomId
      - Tiles only carry small IDs (RegionId/RoomId/BuildingId).

   8) Selection / Highlight / Debug
      - A UI/debug layer keeps: SelectedTileIndex, HoveredIndex, etc.
      - Renderer reads that and tints models; do NOT write this into TileData.Flags unless you want it serialized.

   9) Cost & Terrain Layers (optional)
      - If MoveCost varies spatially, keep it in TileData.MoveCost.
      - If you need multiple cost fields (mud, water), keep additional parallel arrays (byte[]).

   10) Serialization / Save-Load
      - Serialize BoardData (Tiles array + dimensions), plus the other systems' arrays (Occupancy, FOW).
      - Renderer state is transient, re-derived on load.

   NOTE: Migrating existing code
     - Replace tile.X/Y/Z with BoardData.FromIndex(i, out x, out y, out z).
     - Replace tile.HasFlag(...) with handle.Data.HasFlag or direct TileData.Flags bits.
     - Replace tile.IsOccupied/tile.unit with Occupancy.UnitIdAt[i] lookups.
     - Replace visibility reads with FOW arrays: VisibleNow[i], SeenEver[i], EdgeVisNow[i].
     - Replace SetVisible/tinting with calls into the Renderer/Chunk system.

   With this split, a 5,000 x 5,000 single-layer map:
     - ~12 bytes/tile → ~300 MB for core tiles,
     - + a few compact layers (bitsets/bytes) → still comfortably under ~400–500 MB total,
       instead of tens of GB from per-tile Components & scene refs.
   ===================================================================================== */

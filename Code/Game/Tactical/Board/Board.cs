using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Sandbox;

public sealed class Board : Component
{
	// ===== Public state =====
	[Property] public int Seed = 1234585234;
	[Property] public int Width, Length;
	[Property] public int Height = 1;

	// Optional world offset & layer height for Z stacking
	[Property] public Vector3 WorldOrigin { get; set; } = Vector3.Zero;
	[Property] public float LayerWorldStep { get; set; } = 0f; // set > 0 if you render layers vertically

	public BoardData Data { get; private set; }
	public bool MapLoaded { get; private set; }

	private readonly HashSet<(int x, int y)> RoadSet = new( 1024 );
	private Random Rand;

	// ===== Setup / lifecycle =====
	public void SetParameters( int width, int length, int height = 1 )
	{
		RoadSet.Clear();
		Seed = (int)(Time.Now * 1000);
		Width = width;
		Length = length;
		Height = Math.Max( 1, height );
		Rand = new Random( Seed );
		Log.Info( $"Board set: {Width}x{Length}x{Height}, Seed={Seed}" );
	}

	protected override void OnDisabled() => CloseMap();

	// ===== Main flow =====
	public async Task Initialize()
	{
		if ( MapLoaded ) { Log.Warning( "Map already generated. Close first." ); return; }

		Data = new BoardData( Width, Length, Height );
		await InitializeTilesAsync();

		MapLoaded = true;
		TacticalEvents.RaiseMapGenerated();
	}

	[Button]
	public void CloseMap()
	{
		Data = null;
		RoadSet.Clear();
		MapLoaded = false;
		TacticalEvents.RaiseMapClosed();
	}

	// ===== Generation (pure data) =====
	private async Task InitializeTilesAsync()
	{
		const int batch = 200000;
		int total = Width * Length * Height;
		int written = 0;

		while ( written < total )
		{
			int n = Math.Min( batch, total - written );
			for ( int i = 0; i < n; i++ )
			{
				ref var td = ref Data.RefAtIndex( written + i );
				td.MoveCost = 1; // default
			}
			written += n;
			await Task.Frame();
		}
	}

	

	// ===== Roads (example data writing) =====
	public void GenerateRoads()
	{
		if ( Data == null ) return;
		RoadSet.Clear();

		int horizY = Rand.Int( Length / 2, Length );
		int horizWidth = Rand.Int( 4, 8 );
		float horizWarpAmp = Rand.Float( 1f, 2f );

		for ( int x = 0; x < Width; x++ )
		{
			int yOffset = (int)(MathF.Sin( x * 0.15f ) * horizWarpAmp);
			for ( int w = 0; w < horizWidth; w++ )
			{
				int y = horizY + yOffset + w;
				if ( IsInBounds( x, y ) ) SetRoadTile( x, y, 0 );
			}
		}

		int vertX = Rand.Int( Width / 2, Width );
		int vertWidth = Rand.Int( 3, 8 );
		float vertWarpAmp = Rand.Float( 1f, 2f );

		for ( int y = 0; y < Length; y++ )
		{
			int xOffset = (int)(MathF.Cos( y * 0.15f ) * vertWarpAmp);
			for ( int w = 0; w < vertWidth; w++ )
			{
				int x = vertX + xOffset + w;
				if ( IsInBounds( x, y ) ) SetRoadTile( x, y, 0 );
			}
		}

		AddRoadDamage();
	}

	private void SetRoadTile( int x, int y, int z )
	{
		ref var td = ref Data.RefAt( x, y, z );
		td.SetFlag( TileFlags.Road, true );
		td.SetFlag( TileFlags.Generated, true );
		RoadSet.Add( (x, y) );
	}

	private void AddRoadDamage( float damageChance = 0.05f )
	{
		if ( damageChance <= 0f ) return;
		var toBreak = new List<(int x, int y)>( RoadSet.Count / 10 );

		foreach ( var xy in RoadSet )
			if ( Rand.Float() < damageChance ) toBreak.Add( xy );

		foreach ( var (x, y) in toBreak )
		{
			ref var td = ref Data.RefAt( x, y, 0 );
			td.SetFlag( TileFlags.Road, false );
			RoadSet.Remove( (x, y) );
		}
	}

	// ===== Buildings (pure flags) =====
	public bool CanPlaceBuilding( BuildingDefinition def, int x, int y )
	{
		if ( def == null ) return false;
		if ( x < 0 || y < 0 || x + def.Length > Length || y + def.Width > Width )
			return false;

		for ( int i = 0; i < def.Length; i++ )
			for ( int j = 0; j < def.Width; j++ )
			{
				ref var td = ref Data.RefAt( x + i, y + j, 0 );
				if ( td.HasFlag( TileFlags.Generated ) || td.HasFlag( TileFlags.Road ) )
					return false;
			}
		return true;
	}

	public async Task PlaceBuilding( Vector2 origin, BuildingDefinition def, int buildingID )
	{
		int ox = (int)origin.x;
		int oy = (int)origin.y;

		for ( int i = 0; i < def.Length; i++ )
			for ( int j = 0; j < def.Width; j++ )
				Data.RefAt( ox + i, oy + j, 0 ).SetFlag( TileFlags.Generated, true );

		for ( int i = 0; i < def.Length; i++ )
		{
			Data.RefAt( ox + i, oy, 0 ).SetFlag( TileFlags.Wall, true );
			Data.RefAt( ox + i, oy + def.Width - 1, 0 ).SetFlag( TileFlags.Wall, true );
		}
		for ( int j = 0; j < def.Width; j++ )
		{
			Data.RefAt( ox, oy + j, 0 ).SetFlag( TileFlags.Wall, true );
			Data.RefAt( ox + def.Length - 1, oy + j, 0 ).SetFlag( TileFlags.Wall, true );
		}

		int dx = ox + def.Length / 2;
		int dy = oy;
		ref var door = ref Data.RefAt( dx, dy, 0 );
		door.SetFlag( TileFlags.Wall, false );
		door.SetFlag( TileFlags.Door, true );

		await Task.CompletedTask;
	}

	// ===== Queries / helpers =====

	// --- WORLD -> GRID / INDEX / HANDLE ---

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool WorldToGrid( Vector3 world, out int x, out int y, out int z )
	{
		float ts = GameConstants.Map.TILESIZE;
		Vector3 local = world - WorldOrigin;
		x = (int)MathF.Floor( local.x / ts );
		y = (int)MathF.Floor( local.y / ts );
		// If you encode layers in world Z, decode here. Otherwise default to 0.
		z = LayerWorldStep > 0f ? (int)MathF.Round( local.z / LayerWorldStep ) : 0;
		return IsInBounds( x, y ) && (uint)z < (uint)Height;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public int WorldToIndex( Vector3 world )
	{
		if ( !WorldToGrid( world, out int x, out int y, out int z ) ) return -1;
		return Index( x, y, z );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool TryWorldToIndex( Vector3 world, out int index )
	{
		index = WorldToIndex( world );
		return index >= 0;
	}

	public bool TryGetHandleFromWorld( Vector3 world, out TileHandle handle )
	{
		handle = default;
		if ( !WorldToGrid( world, out int x, out int y, out int z ) ) return false;
		return TryGetTileHandle( x, y, z, out handle );
	}

	public readonly struct TileHit
	{
		public readonly int X, Y, Z, Index;
		public readonly Vector3 HitPosition;
		public readonly Vector3 CenterWorld;
		public readonly BBox AabbWorld;
		public readonly float U, V;

		public TileHit( int x, int y, int z, int index, Vector3 hit, Vector3 center, BBox aabb, float u, float v )
		{ X = x; Y = y; Z = z; Index = index; HitPosition = hit; CenterWorld = center; AabbWorld = aabb; U = u; V = v; }
	}

	public bool TryWorldToTileHit( Vector3 world, out TileHit hit )
	{
		hit = default;
		if ( !WorldToGrid( world, out int x, out int y, out int z ) ) return false;

		float ts = GameConstants.Map.TILESIZE;
		Vector3 bl = GridToWorldBottomLeft( x, y, z );
		Vector3 center = GridToWorldCenter( x, y, z );

		float u = Math.Clamp( (world.x - bl.x) / ts, 0f, 1f );
		float v = Math.Clamp( (world.y - bl.y) / ts, 0f, 1f );

		var aabb = new BBox( bl, bl + new Vector3( ts, ts, LayerWorldStep ) );
		int idx = Index( x, y, z );

		hit = new TileHit( x, y, z, idx, world, center, aabb, u, v );
		return true;
	}


	public bool TryGetTileHandle( int index, out TileHandle handle )
	{
		handle = default;
		if ( !IsValidIndex( index ) || Data is null ) return false;
		handle = new TileHandle( Data, index );
		return true;
	}

	public bool TryGetTileHandle( int x, int y, int z, out TileHandle handle )
	{
		handle = default;
		if ( !IsInBounds( x, y ) || (uint)z >= (uint)Height || Data is null ) return false;
		handle = new TileHandle( Data, Index( x, y, z ) );
		return true;
	}

	// Unsafe (throws if OOB). Useful when you already validated bounds.
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public ref TileData RefAtWorld( Vector3 world )
	{
		int idx = WorldToIndex( world );
		if ( idx < 0 ) throw new ArgumentOutOfRangeException( nameof( world ), "World position outside board." );
		return ref Data.RefAtIndex( idx );
	}

	// --- GRID / INDEX -> WORLD ---

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public Vector3 GridToWorldBottomLeft( int x, int y, int z = 0 )
	{
		float ts = GameConstants.Map.TILESIZE;
		return WorldOrigin + new Vector3( x * ts, y * ts, z * LayerWorldStep );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public Vector3 GridToWorldCenter( int x, int y, int z = 0 )
	{
		float ts = GameConstants.Map.TILESIZE;
		return WorldOrigin + new Vector3( (x + 0.5f) * ts, (y + 0.5f) * ts, z * LayerWorldStep );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public Vector3 IndexToWorldCenter( int index )
	{
		FromIndex( index, out int x, out int y, out int z );
		return GridToWorldCenter( x, y, z );
	}



	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public Vector3 SnapWorldToTileCenter( Vector3 world )
	{
		return TryWorldToIndex( world, out int idx ) ? IndexToWorldCenter( idx ) : world;
	}

	// --- Misc grid utilities ---

	public int FindNearestRoadIndex( int startIndex, int maxRadius = 20 )
	{
		if ( Data == null || !IsValidIndex( startIndex ) ) return -1;
		FromIndex( startIndex, out var sx, out var sy, out var sz );

		for ( int r = 1; r <= maxRadius; r++ )
		{
			for ( int dx = -r; dx <= r; dx++ )
			{
				int nx1 = sx + dx, ny1 = sy - r;
				int nx2 = sx + dx, ny2 = sy + r;
				if ( IsInBounds( nx1, ny1 ) && RoadSet.Contains( (nx1, ny1) ) ) return Index( nx1, ny1, sz );
				if ( IsInBounds( nx2, ny2 ) && RoadSet.Contains( (nx2, ny2) ) ) return Index( nx2, ny2, sz );
			}
			for ( int dy = -r + 1; dy <= r - 1; dy++ )
			{
				int nx1 = sx - r, ny1 = sy + dy;
				int nx2 = sx + r, ny2 = sy + dy;
				if ( IsInBounds( nx1, ny1 ) && RoadSet.Contains( (nx1, ny1) ) ) return Index( nx1, ny1, sz );
				if ( IsInBounds( nx2, ny2 ) && RoadSet.Contains( (nx2, ny2) ) ) return Index( nx2, ny2, sz );
			}
		}
		return -1;
	}

	public List<int> GetCardinalNeighborIndices( int x, int y, int z )
	{
		var neighbors = new List<int>( 4 );
		AddIfIndex( x + 1, y, z, neighbors );
		AddIfIndex( x - 1, y, z, neighbors );
		AddIfIndex( x, y + 1, z, neighbors );
		AddIfIndex( x, y - 1, z, neighbors );
		return neighbors;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public (int x, int y, int z) CoordsFromIndex( int i )
	{
		Data.FromIndex( i, out var x, out var y, out var z );
		return (x, y, z);
	}

	// ===== Core math & bounds =====
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public int Index( int x, int y, int z ) => Data.Index( x, y, z );

	public void FromIndex( int i, out int x, out int y, out int z ) => Data.FromIndex( i, out x, out y, out z );

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool IsInBounds( int x, int y ) => (uint)x < (uint)Width && (uint)y < (uint)Length;

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public bool IsValidIndex( int i )
	{
		int size = Width * Length * Math.Max( 1, Height );
		return (uint)i < (uint)size;
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	private void AddIfIndex( int x, int y, int z, List<int> list )
	{
		if ( IsInBounds( x, y ) ) list.Add( Index( x, y, z ) );
	}

	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public TileHandle GetHandle( int x, int y, int z ) => new TileHandle( Data, Index( x, y, z ) );


	public bool TryWorldToTile( Vector3 worldPos, out int x, out int y )
	{
		float ts = GameConstants.Map.TILESIZE;
		var local = worldPos - WorldOrigin;

		x = (int)MathF.Floor( local.x / ts );
		y = (int)MathF.Floor( local.y / ts );

		if ( x < 0 || y < 0 || x >= Width || y >= Length )
			return false;

		return true;
	}
}




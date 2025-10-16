using Sandbox;
using System;
using System.Collections.Generic;

public sealed class TerrainColliderChunks : Component
{
	[Property] public Board Board { get; set; }
	[Property] public HeightClassMap HeightMap { get; set; }

	[Property] public int LayerZ { get; set; } = 0;         // which board Z-layer to bake
	[Property] public int ChunkSize { get; set; } = 64;     // tiles per side per chunk (32–128 is typical)
	[Property] public bool IncludeRamps { get; set; } = true; // build sloped faces for |Δ|=1 across edges
	[Property] public int CliffThresholdLevels { get; set; } = 2; // build vertical walls when |Δ| >= this
	[Property] public float HeightScale { get; set; } = 5f; // multiply meters if your visuals use a scale
	[Property] public int BuildsPerFrame { get; set; } = 2; // amortize heavy builds
	[Property] public bool BuildAllOnAwake { get; set; } = true;

	[Property] public float VisualLevelLift = 5f;    // e.g. 0.25f if visuals use 0.25m per level
	[Property] public bool UseVisualHeight = false; // if HeightMap exposes “visual meters” directly

	// --- chunk state ---
	

	private void ApplyMeshToChunk_WithModelCollider( Chunk ch, List<Vector3> verts, List<int> tris )
	{
		// Ensure a GO + ModelCollider exists
		if ( ch.GO == null || !ch.GO.IsValid )
		{
			ch.GO = new GameObject( $"terrain_collider_{ch.Key.cx}_{ch.Key.cy}" );
			ch.GO.Parent = GameObject;
		}

		ch.MC = ch.GO.GetComponent<ModelCollider>() ?? ch.GO.AddComponent<ModelCollider>();

		// Build a collision-only model
		var mb = new ModelBuilder();

		// Important: use your triangle list (non-convex OK)
		// Winding doesn't matter for physics here, but we used CCW above anyway.
		mb.AddCollisionMesh( verts.ToArray(), tris.ToArray() );
	

		// Optional: add a tiny invisible render so it’s visible in editor (comment out if not needed)
		// mb.AddMaterial( Material.Load( "materials/editor/invisible.vmat" ) );
		// mb.AddMesh( verts.ToArray(), tris.ToArray(), Transform.Identity );

		ch.CollisionModel = mb.Create();           // runtime model asset

		ch.MC.Model = ch.CollisionModel;           // registers static triangle-mesh collision
												   // No Rigidbody needed for static terrain
	}


	private readonly Dictionary<(int, int), Chunk> _chunks = new();

	protected override void OnAwake()
	{
		if ( BuildAllOnAwake ) BuildAll();
	}

	[Button( "Rebuild All" )]
	public void BuildAll()
	{
		if ( Board == null || HeightMap == null ) { Log.Warning( "TerrainColliderChunks: missing Board/HeightMap" ); return; }

		// allocate chunk shells
		int cs = Math.Max( 1, ChunkSize );
		int cmaxX = (Board.Width + cs - 1) / cs;
		int cmaxY = (Board.Length + cs - 1) / cs;

		for ( int cy = 0; cy < cmaxY; cy++ )
			for ( int cx = 0; cx < cmaxX; cx++ )
			{
				var key = (cx, cy);
				if ( !_chunks.TryGetValue( key, out var ch ) )
				{
					ch = new Chunk { Key = key };
					_chunks[key] = ch;
				}
				ch.Wanted = true;
			}
	}

	protected override void OnUpdate()
	{
		if ( Board == null || HeightMap == null ) return;

		int built = 0;
		foreach ( var kv in _chunks )
		{
			if ( built >= BuildsPerFrame ) break;
			var ch = kv.Value;
			if ( !ch.Wanted ) continue;

			int stamp = GetChunkStamp( ch.Key.cx, ch.Key.cy );
			if ( ch.GO == null || !ch.GO.IsValid || stamp != ch.Stamp )
			{
				BuildChunk( ch );
				ch.Stamp = stamp;
				built++;
			}
		}
	}

	// ------------------------------------------------------------------
	// Building one chunk
	// ------------------------------------------------------------------
	private void BuildChunk( Chunk ch )
	{
		float ts = GameConstants.Map.TILESIZE;
		float mpl = HeightMap.MetersPerLevel * HeightScale;         // <- set HeightScale to your visual lift (e.g. 0.25f)
		float zBase = LayerZ * GameConstants.Map.LAYERHEIGHT;

		// ensure GO/Collider
		if ( ch.GO == null || !ch.GO.IsValid )
		{
			ch.GO = new GameObject( $"terrain_collider_{ch.Key.cx}_{ch.Key.cy}" );
			ch.GO.Parent = GameObject;
		}
		ch.GO.Tags.Add( "terrain" );

		// CHUNK TRANSFORM: place the parent at the world-space origin of this chunk (no scale!)
		int x0 = ch.Key.cx * ChunkSize;
		int y0 = ch.Key.cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		ch.GO.WorldPosition = new Vector3( x0 * ts, y0 * ts, zBase );
		ch.GO.WorldRotation = Rotation.Identity;
		ch.GO.WorldScale = Vector3.One;

		var verts = ListPool<Vector3>.Rent();
		var tris = ListPool<int>.Rent();

		// helper: height at tile center (meters, LOCAL—do not add zBase here)
		float H( int x, int y ) => HeightMap.GetHeightClass( x, y ) * mpl;

		// Build in LOCAL chunk space: subtract x0/y0 for XY; Z = just height
		for ( int y = y0; y < y1; y++ )
			for ( int x = x0; x < x1; x++ )
			{
				float h = H( x, y );
				float lxA = (x - x0) * ts, lxB = (x + 1 - x0) * ts;
				float lyA = (y - y0) * ts, lyB = (y + 1 - y0) * ts;

				// ---- top quad (flat) ----
				AddQuad( verts, tris,
					new Vector3( lxA, lyA, h ),
					new Vector3( lxB, lyA, h ),
					new Vector3( lxB, lyB, h ),
					new Vector3( lxA, lyB, h ) );

				// ---- +X edge (between (x,y) and (x+1,y)) ----
				if ( x + 1 < Board.Width )
				{
					float hn = H( x + 1, y );
					int d = Math.Sign( HeightMap.GetHeightClass( x + 1, y ) - HeightMap.GetHeightClass( x, y ) );

					if ( d != 0 )
					{
						if ( IncludeRamps && Math.Abs( d ) == 1 )
						{
							float lxL = (x + 0.5f - x0) * ts;
							float lxR = (x + 1.5f - x0) * ts;

							AddQuad( verts, tris,
								new Vector3( lxL, lyA, h ),
								new Vector3( lxR, lyA, hn ),
								new Vector3( lxR, lyB, hn ),
								new Vector3( lxL, lyB, h ) );
						}
						else if ( Math.Abs( HeightMap.GetHeightClass( x + 1, y ) - HeightMap.GetHeightClass( x, y ) ) >= CliffThresholdLevels )
						{
							float high = Math.Max( h, hn ), low = Math.Min( h, hn );
							float lxE = (x + 1 - x0) * ts;

							AddQuad( verts, tris,
								new Vector3( lxE, lyA, low ),
								new Vector3( lxE, lyA, high ),
								new Vector3( lxE, lyB, high ),
								new Vector3( lxE, lyB, low ) );
						}
					}
				}

				// ---- +Y edge (between (x,y) and (x,y+1)) ----
				if ( y + 1 < Board.Length )
				{
					float hn = H( x, y + 1 );
					int d = Math.Sign( HeightMap.GetHeightClass( x, y + 1 ) - HeightMap.GetHeightClass( x, y ) );

					if ( d != 0 )
					{
						if ( IncludeRamps && Math.Abs( d ) == 1 )
						{
							float lyD = (y + 0.5f - y0) * ts;
							float lyU = (y + 1.5f - y0) * ts;

							AddQuad( verts, tris,
								new Vector3( lxA, lyD, h ),
								new Vector3( lxA, lyU, hn ),
								new Vector3( lxB, lyU, hn ),
								new Vector3( lxB, lyD, h ) );
						}
						else if ( Math.Abs( HeightMap.GetHeightClass( x, y + 1 ) - HeightMap.GetHeightClass( x, y ) ) >= CliffThresholdLevels )
						{
							float high = Math.Max( h, hn ), low = Math.Min( h, hn );
							float lyE = (y + 1 - y0) * ts;

							AddQuad( verts, tris,
								new Vector3( lxA, lyE, low ),
								new Vector3( lxA, lyE, high ),
								new Vector3( lxB, lyE, high ),
								new Vector3( lxB, lyE, low ) );
						}
					}
				}
			}

		// Optional skirts (also LOCAL)
		AddBorderSkirts( verts, tris, x0, y0, x1, y1, ts, zBase, mpl );

		// upload collider
		ApplyMeshToChunk_WithModelCollider( ch, verts, tris );

		ListPool<Vector3>.Return( verts );
		ListPool<int>.Return( tris );
	}

	// ------------------------------------------------------------------
	// Helpers
	// ------------------------------------------------------------------
	private int GetChunkStamp( int cx, int cy )
	{
		int x0 = cx * ChunkSize;
		int y0 = cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		// FNV-1a 32-bit
		uint h = 2166136261u;                  // offset basis
		const uint FNV_PRIME = 16777619u;

		// Sample every 4 tiles for speed (use step=1 for exact)
		for ( int y = y0; y < y1; y += 4 )
		{
			for ( int x = x0; x < x1; x += 4 )
			{
				uint v = HeightMap.GetHeightClass( x, y ); // 0..Levels-1

				h ^= v; h *= FNV_PRIME;
				h ^= (uint)x; h *= FNV_PRIME;          // decorrelate repetitive rows
				h ^= (uint)y; h *= FNV_PRIME;
			}
		}

		// Include active layer so stamps differ across Z
		h ^= (uint)LayerZ; h *= FNV_PRIME;                 // or LayerZ if that's your var

		return unchecked((int)h); // cast at the end; overflow is fine
	}
	private static void AddQuad( List<Vector3> v, List<int> t, in Vector3 a, in Vector3 b, in Vector3 c, in Vector3 d )
	{
		// two triangles: a-b-c, a-c-d  (winding CCW when viewed from above)
		int i = v.Count;
		v.Add( a ); v.Add( b ); v.Add( c ); v.Add( d );
		t.Add( i + 0 ); t.Add( i + 1 ); t.Add( i + 2 );
		t.Add( i + 0 ); t.Add( i + 2 ); t.Add( i + 3 );
	}

	// Height in METERS at a grid *corner* (gx,gy) or tile (gx,gy) –
	// pick ONE convention and stick with it; the loop below expects corner grid.
	private float CornerMeters( int gx, int gy )
	{
		// Clamp so we never read outside the board
		gx = Math.Clamp( gx, 0, Board.Width - 1 );
		gy = Math.Clamp( gy, 0, Board.Length - 1 );

		if ( UseVisualHeight && HeightMap is not null )
		{
			// If your map has a smoothed visual height in meters, use it.
			// (Name may differ in your API; adjust accordingly.)
			return HeightMap.GetHeightMeters( gx, gy );
		}

		// Otherwise: discrete class * meters-per-level * your visual lift factor
		byte cls = HeightMap.GetHeightClass( gx, gy );
		return cls * HeightMap.MetersPerLevel * VisualLevelLift;
	}


	private void AddBorderSkirts( List<Vector3> v, List<int> t,
							  int x0, int y0, int x1, int y1,
							  float ts, float zBase /*unused here*/, float mpl )
	{
		const float skirt = 0.5f; // meters
		float LowZ( float meters ) => MathF.Max( 0f, meters - skirt );

		// left edge (local x = 0)
		for ( int y = y0; y < y1; y++ )
		{
			float lxE = 0f;
			float lyA = (y - y0) * ts, lyB = (y + 1 - y0) * ts;
			float h = HeightMap.GetHeightClass( x0, y ) * mpl;
			AddQuad( v, t,
				new Vector3( lxE, lyA, LowZ( h ) ),
				new Vector3( lxE, lyA, h ),
				new Vector3( lxE, lyB, h ),
				new Vector3( lxE, lyB, LowZ( h ) ) );
		}
		// right edge (local x = (x1 - x0)*ts)
		for ( int y = y0; y < y1; y++ )
		{
			float lxE = (x1 - x0) * ts;
			float lyA = (y - y0) * ts, lyB = (y + 1 - y0) * ts;
			float h = HeightMap.GetHeightClass( x1 - 1, y ) * mpl;
			AddQuad( v, t,
				new Vector3( lxE, lyA, LowZ( h ) ),
				new Vector3( lxE, lyA, h ),
				new Vector3( lxE, lyB, h ),
				new Vector3( lxE, lyB, LowZ( h ) ) );
		}
		// bottom edge (local y = 0)
		for ( int x = x0; x < x1; x++ )
		{
			float lyE = 0f;
			float lxA = (x - x0) * ts, lxB = (x + 1 - x0) * ts;
			float h = HeightMap.GetHeightClass( x, y0 ) * mpl;
			AddQuad( v, t,
				new Vector3( lxA, lyE, LowZ( h ) ),
				new Vector3( lxA, lyE, h ),
				new Vector3( lxB, lyE, h ),
				new Vector3( lxB, lyE, LowZ( h ) ) );
		}
		// top edge (local y = (y1 - y0)*ts)
		for ( int x = x0; x < x1; x++ )
		{
			float lyE = (y1 - y0) * ts;
			float lxA = (x - x0) * ts, lxB = (x + 1 - x0) * ts;
			float h = HeightMap.GetHeightClass( x, y1 - 1 ) * mpl;
			AddQuad( v, t,
				new Vector3( lxA, lyE, LowZ( h ) ),
				new Vector3( lxA, lyE, h ),
				new Vector3( lxB, lyE, h ),
				new Vector3( lxB, lyE, LowZ( h ) ) );
		}
	}



	// tiny pooled lists
	private static class ListPool<T>
	{
		private static readonly Stack<List<T>> _pool = new();
		public static List<T> Rent() => _pool.Count > 0 ? _pool.Pop() : new List<T>();
		public static void Return( List<T> list ) { list.Clear(); _pool.Push( list ); }
	}
}
public sealed class Chunk
{
	public (int cx, int cy) Key;
	public GameObject GO;
	public ModelCollider MC;   // ModelCollider from your list
	public Model CollisionModel; // keep a ref so GC doesn't collect it
	public int Stamp = int.MinValue;
	public bool Wanted = true;
}

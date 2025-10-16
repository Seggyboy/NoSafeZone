using Sandbox;
using System;

/// <summary>
/// GrassFoliageRenderer
/// - Batches grass blades into one dynamic model per chunk (no per-blade GOs).
/// - Places blades only on allowed tile types (maskable).
/// - Packs per-blade params into vertex data (species, bend, phase, size).
/// - Wind & billboard are done in the material/shader.
/// 
/// Shader expectations (easy Shader Graph):
///   VertexColor.r : species index normalized [0..1]  (0..SpeciesCount-1) / max(1,SpeciesCount-1)
///   VertexColor.g : bend strength [0..1]
///   VertexColor.b : phase/random [0..1]  (desync wind)
///   VertexColor.a : 1
///   TexCoord0.xy  : standard 0..1 blade UV
///   TexCoord1.x   : blade width  (meters)
///   TexCoord1.y   : blade height (meters)
/// 
/// SceneObject Attributes set here (read them in your shader as Variables/Attributes):
///   "WindDir"      : Vector2 (unit)
///   "WindAmp"      : float
///   "WindFreq"     : float
/// 
/// Billboard in shader:
///   - Expand card in VS using camera right & world up (or fully camera-facing).
///   - Apply wind: center.xz += sin(_Time*WindFreq + phase*Tau) * WindAmp * bend * WindDir
/// 
/// Performance:
///   - 1 draw per chunk, no per-frame CPU work (unless you change settings).
///   - Rebuilds only when asked or when dimensions change.
/// </summary>
public sealed class GrassFoliageRenderer : Component
{
	[Property] public Board Board { get; set; }
	[Property] public HeightClassMap HeightMap { get; set; }

	// Shared with your tiles
	[Property] public float TileSize { get; set; } = 64f;
	[Property] public int LayerZ { get; set; } = 0;

	// Chunking / building
	[Property] public int ChunkSize { get; set; } = 32;      // tiles per chunk side
	[Property] public int BuildsPerFrame { get; set; } = 2;
	[Property] public bool BuildAllOnAwake { get; set; } = true;
	[Property] public bool BuildColliderToo { get; set; } = false; // grass visible only

	// Density and appearance
	[Property] public float BladesPerTile { get; set; } = 6f; // average per tile (Poisson)
	[Property] public int SpeciesCount { get; set; } = 2;     // how many atlas slices/species you use
	[Property] public Vector2 BladeSizeRange { get; set; } = new( 0.06f, 0.14f ); // width..height (m)
	[Property] public float BendStrength { get; set; } = 0.6f;     // 0..1 default per-blade bend

	// Placement mask (only place on these tile types; -1 = any)
	// 0=Grass,1=Rock,2=Dirt,3=Sand (match your tile renderer)
	[Property] public bool AllowGrass { get; set; } = true;
	[Property] public bool AllowRock { get; set; } = false;
	[Property] public bool AllowDirt { get; set; } = true;
	[Property] public bool AllowSand { get; set; } = false;

	// Wind (read as attributes in shader)
	[Property] public Vector2 WindDir { get; set; } = new( 1, 0 );
	[Property] public float WindAmp { get; set; } = 0.05f;
	[Property] public float WindFreq { get; set; } = 1.4f;

	// Material used by grass (do billboard & wind there)
	[Property] public Material GrassMaterial { get; set; }

	// Randomness
	[Property] public int Seed { get; set; } = 1337;

	// Safety caps
	[Property] public int MaxBladesPerChunk { get; set; } = 20000;

	private readonly Dictionary<(int, int), Chunk> _chunks = new();

	private sealed class Chunk
	{
		public (int cx, int cy) Key;
		public GameObject GO;
		public ModelRenderer MR;
		public int Stamp = int.MinValue;
		public bool Wanted = true;
	}


	private struct GrassVertex
	{
		public Vector3 Position;     // center (will be expanded to card in VS)
		public Vector3 Normal;       // up (0,0,1)
		public Vector4 Tangent;      // camera-right sign helper; we keep (1,0,0,1)
		public Vector2 TexCoord0;    // 0..1 for blade
		public Vector2 TexCoord1;    // width (x), height (y)
		public Vector4 Color;        // species/bend/phase/1
	}

	protected override void OnAwake()
	{
		if ( BuildAllOnAwake ) MarkAllWanted();
	}

	[Button( "Rebuild All" )]
	public void MarkAllWanted()
	{
		if ( Board == null || HeightMap == null )
		{
			Log.Warning( "GrassFoliageRenderer: missing Board/HeightMap" );
			return;
		}
		int cs = Math.Max( 1, ChunkSize );
		int cmaxX = (Board.Width + cs - 1) / cs;
		int cmaxY = (Board.Length + cs - 1) / cs;

		for ( int cy = 0; cy < cmaxY; cy++ )
		{
			for ( int cx = 0; cx < cmaxX; cx++ )
			{
				var key = (cx, cy);
				if ( !_chunks.TryGetValue( key, out var ch ) )
				{
					ch = new Chunk { Key = key };
					_chunks[key] = ch;
				}
				ch.Wanted = true;
				ch.Stamp = int.MinValue; // force rebuild
			}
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

	private int GetChunkStamp( int cx, int cy )
	{
		// Anything that should retrigger a rebuild can go here (height/type/wind/density/etc).
		// Keep it stable unless properties change.
		uint h = 2166136261u, P = 16777619u;
		void MixUint( uint v ) { h ^= v; h *= P; }

		MixUint( (uint)cx ); MixUint( (uint)cy );
		MixUint( (uint)Seed );
		MixUint( (uint)(TileSize * 1000f) );
		MixUint( (uint)(BladesPerTile * 1000f) );
		MixUint( (uint)(SpeciesCount) );
		MixUint( (uint)(BendStrength * 1000f) );
		MixUint( (uint)(AllowGrass ? 1u : 0u) );
		MixUint( (uint)(AllowRock ? 1u : 0u) );
		MixUint( (uint)(AllowDirt ? 1u : 0u) );
		MixUint( (uint)(AllowSand ? 1u : 0u) );

		// Include a cheap sample of heights so changes reroll foliage layout
		int x0 = cx * ChunkSize, y0 = cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );
		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );

		for ( int y = y0; y < y1; y += 4 )
		{
			for ( int x = x0; x < x1; x += 4 )
			{
				int sx = Math.Clamp( x, 0, hmW - 1 );
				int sy = Math.Clamp( y, 0, hmH - 1 );
				MixUint( (uint)(HeightMap.GetHeightClass( sx, sy ) * 97.0f) );
			}
		}
		return unchecked((int)h);
	}

	private void BuildChunk( Chunk ch )
	{
		float ts = TileSize;

		if ( ch.GO == null || !ch.GO.IsValid )
			ch.GO = new GameObject( $"grass_chunk_{ch.Key.cx}_{ch.Key.cy}" ) { Parent = GameObject };

		ch.GO.Tags.Add( "foliage" );
		ch.GO.WorldRotation = Rotation.Identity;
		ch.GO.WorldScale = Vector3.One;

		int x0 = ch.Key.cx * ChunkSize;
		int y0 = ch.Key.cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		ch.GO.WorldPosition = new Vector3( x0 * ts, y0 * ts, 0f );

		int tilesX = x1 - x0;
		int tilesY = y1 - y0;
		if ( tilesX <= 0 || tilesY <= 0 )
		{
			ch.Wanted = false;
			var mr0 = ch.GO.GetComponent<ModelRenderer>();
			if ( mr0 != null ) mr0.Model = null;
			return;
		}

		// Estimate & cap
		int est = (int)MathF.Min( MaxBladesPerChunk, MathF.Ceiling( tilesX * tilesY * BladesPerTile ) );
		// Each blade = 4 verts, 6 indices (single quad)
		var verts = new GrassVertex[Math.Max( 4, est * 4 )];
		var idx = new int[Math.Max( 6, est * 6 )];
		int vCount = 0, iCount = 0, blades = 0;

		// RNG per chunk
		var rng = new Random( Hash( Seed, ch.Key.cx, ch.Key.cy ) );

		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );

		for ( int ty = 0; ty < tilesY; ty++ )
		{
			for ( int tx = 0; tx < tilesX; tx++ )
			{
				int gx = x0 + tx, gy = y0 + ty;

				// Optional: filter by tile type (use same logic as your tile renderer)
				int type = ClassifyTileType( gx, gy );
				if ( !IsAllowedType( type ) ) continue;

				// Poisson-ish: draw N from Poisson(lambda=BladesPerTile)
				int count = SamplePoisson( rng, BladesPerTile, max: 16 );
				for ( int k = 0; k < count; k++ )
				{
					if ( blades >= MaxBladesPerChunk ) break;

					// jitter inside tile
					float jx = (float)rng.NextDouble();
					float jy = (float)rng.NextDouble();

					float wx = (tx + jx) * ts;
					float wy = (ty + jy) * ts;

					// height of ground (top of that tile layer)
					int sx = Math.Clamp( gx, 0, hmW - 1 );
					int sy = Math.Clamp( gy, 0, hmH - 1 );
					float hLevel = HeightMap.GetHeightClass( sx, sy );
					float z = LayerZ * GameConstants.Map.LAYERHEIGHT + hLevel * HeightMap.MetersPerLevel;

					// species / bend / phase / size
					int speciesIdx = SpeciesCount <= 1 ? 0 : rng.Next( SpeciesCount );
					float speciesNorm = SpeciesCount <= 1 ? 0f : (speciesIdx / (float)(SpeciesCount - 1));
					float bend = Math.Clamp( (float)(BendStrength * (0.7 + 0.6 * rng.NextDouble())), 0f, 1f );
					float phase = (float)rng.NextDouble();

					// size (TexCoord1)
					float width = MathX.Lerp( BladeSizeRange.x * 0.6f, BladeSizeRange.x * 1.4f, (float)rng.NextDouble() );
					float height = MathX.Lerp( BladeSizeRange.y * 0.7f, BladeSizeRange.y * 1.3f, (float)rng.NextDouble() );

					// store one quad centered at (wx,wy,z) — we expand to billboard in shader
					AddBlade( new Vector3( wx, wy, z ), width, height,
						new Vector4( speciesNorm, bend, phase, 1f ),
						ref vCount, ref iCount, verts, idx );

					blades++;
				}
			}
		}

		Array.Resize( ref verts, Math.Max( vCount, 4 ) );
		Array.Resize( ref idx, Math.Max( iCount, 6 ) );

		UploadChunkModel( ch, verts, idx );

		// push wind params to material attrs
		var so = ch.GO.GetComponent<ModelRenderer>()?.SceneObject;
		if ( so != null )
		{
			Vector2 w = WindDir.Length.AlmostEqual( 0f ) ? new Vector2( 1, 0 ) : WindDir.Normal;
			so.Attributes.Set( "WindDir", w );
			so.Attributes.Set( "WindAmp", WindAmp );
			so.Attributes.Set( "WindFreq", WindFreq );
		}
	}

	private static void AddBlade( Vector3 center, float width, float height, Vector4 color,
		ref int vCount, ref int iCount, GrassVertex[] vtx, int[] idx )
	{
		// We keep a degenerate card here (points on center); shader expands to billboard using camera vectors.
		// Still provide a consistent tangent & up so normal transform works.
		Vector3 up = Vector3.Up;
		Vector4 tangent = new Vector4( 1, 0, 0, 1 );

		int i0 = vCount;

		// UV0 0..1, UV1 packs width/height
		vtx[vCount++] = new GrassVertex { Position = center, Normal = up, Tangent = tangent, TexCoord0 = new Vector2( 0, 0 ), TexCoord1 = new Vector2( width, height ), Color = color };
		vtx[vCount++] = new GrassVertex { Position = center, Normal = up, Tangent = tangent, TexCoord0 = new Vector2( 1, 0 ), TexCoord1 = new Vector2( width, height ), Color = color };
		vtx[vCount++] = new GrassVertex { Position = center, Normal = up, Tangent = tangent, TexCoord0 = new Vector2( 1, 1 ), TexCoord1 = new Vector2( width, height ), Color = color };
		vtx[vCount++] = new GrassVertex { Position = center, Normal = up, Tangent = tangent, TexCoord0 = new Vector2( 0, 1 ), TexCoord1 = new Vector2( width, height ), Color = color };

		// triangles
		idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 1; idx[iCount++] = i0 + 2;
		idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 2; idx[iCount++] = i0 + 3;
	}

	private void UploadChunkModel( Chunk ch, GrassVertex[] vtx, int[] idx )
	{
		if ( GrassMaterial == null )
			GrassMaterial = Material.Load( "materials/dev/reflectivity_30.vmat" );

		var mesh = new Mesh
		{
			Material = GrassMaterial,
			PrimitiveType = MeshPrimitiveType.Triangles
		};

		mesh.CreateVertexBuffer<GrassVertex>( vtx.Length,
			new[]
			{
				new VertexAttribute(VertexAttributeType.Position,  VertexAttributeFormat.Float32, 3),
				new VertexAttribute(VertexAttributeType.Normal,    VertexAttributeFormat.Float32, 3),
				new VertexAttribute(VertexAttributeType.Tangent,   VertexAttributeFormat.Float32, 4),
				new VertexAttribute(VertexAttributeType.TexCoord,  VertexAttributeFormat.Float32, 2), // UV0
				new VertexAttribute(VertexAttributeType.TexCoord, VertexAttributeFormat.Float32, 2), // UV1 (size)
				new VertexAttribute(VertexAttributeType.Color,     VertexAttributeFormat.Float32, 4)
			}
		);

		mesh.CreateIndexBuffer( idx.Length );
		mesh.SetVertexBufferData<GrassVertex>( vtx );
		mesh.SetIndexBufferData( idx );
		mesh.SetVertexRange( 0, vtx.Length );
		mesh.SetIndexRange( 0, idx.Length );

		// Model
		var mb = new ModelBuilder().WithName( $"grass_model_{ch.Key.cx}_{ch.Key.cy}" );
		mb.AddMesh( mesh );
		var model = mb.Create();

		ch.MR = ch.GO.GetComponent<ModelRenderer>() ?? ch.GO.AddComponent<ModelRenderer>();
		ch.MR.Model = model;

		if ( BuildColliderToo )
		{
			// Optional: very cheap collider (or skip entirely for grass)
			var mc = ch.GO.GetComponent<ModelCollider>() ?? ch.GO.AddComponent<ModelCollider>();
			var cmb = new ModelBuilder();
			var pos = new Vector3[vtx.Length];
			for ( int i = 0; i < vtx.Length; i++ ) pos[i] = vtx[i].Position;
			cmb.AddCollisionMesh( pos, idx );
			mc.Model = cmb.Create();
		}
	}

	// Tile type mask helpers (match your terrain classification)
	private bool IsAllowedType( int t )
	{
		return (t == 0 && AllowGrass) || (t == 1 && AllowRock) || (t == 2 && AllowDirt) || (t == 3 && AllowSand);
	}
	private int ClassifyTileType( int gx, int gy )
	{
		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );
		gx = Math.Clamp( gx, 0, hmW - 1 );
		gy = Math.Clamp( gy, 0, hmH - 1 );
		float h = HeightMap.GetHeightClass( gx, gy ) * HeightMap.MetersPerLevel;
		if ( h < 1.0f ) return 3; // sand
		if ( h < 3.0f ) return 0; // grass
		if ( h < 5.0f ) return 2; // dirt
		return 1;                 // rock
	}

	// Small helpers
	private static int Hash( int seed, int a, int b )
	{
		unchecked
		{
			int h = 146959810;
			h = (h ^ seed) * 16777619;
			h = (h ^ a) * 16777619;
			h = (h ^ b) * 16777619;
			return h;
		}
	}
	private static int SamplePoisson( Random rng, float lambda, int max = 20 )
	{
		// Knuth’s algorithm (good enough for placement), clamped
		if ( lambda <= 0f ) return 0;
		double L = Math.Exp( -lambda );
		int k = 0;
		double p = 1.0;
		do { k++; p *= rng.NextDouble(); } while ( p > L && k < max );
		return Math.Max( 0, k - 1 );
	}
}

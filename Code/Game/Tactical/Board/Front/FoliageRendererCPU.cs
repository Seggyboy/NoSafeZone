using Sandbox;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

/// <summary>
/// CPU grass renderer: builds crossed-card blades as real geometry per chunk.
/// - 1 draw per chunk (ModelRenderer per chunk), no shader-side billboarding needed.
/// - Each blade = 2 quads (cross), with UV0 0..1 and per-blade species in VertexColor.r.
/// - Use a cutout/alpha-tested, TWO-SIDED material for best results.
/// 
/// Vertex layout:
///   Position, Normal, Tangent, TexCoord0 (0..1), Color (r=speciesNorm, g/b/a spare)
/// 
/// Masking follows your tile types: 0=Grass, 1=Rock, 2=Dirt, 3=Sand.
/// </summary>
public sealed class GrassFoliageRendererCPU : Component
{
	[Property] public Board Board { get; set; }
	[Property] public HeightClassMap HeightMap { get; set; }

	// map/layer dimensions
	[Property] public float TileSize { get; set; } = 64f;
	[Property] public int LayerZ { get; set; } = 0;

	// chunking
	[Property] public int ChunkSize { get; set; } = 32;
	[Property] public int BuildsPerFrame { get; set; } = 2;
	[Property] public bool BuildAllOnAwake { get; set; } = true;
	[Property] public bool BuildColliderToo { get; set; } = false;

	// population & look
	[Property] public float BladesPerTile { get; set; } = 6f;
	[Property] public int SpeciesCount { get; set; } = 4;
	[Property] public Vector2 WidthRange { get; set; } = new( 0.03f, 0.07f );   // meters
	[Property] public Vector2 HeightRange { get; set; } = new( 0.20f, 0.35f );  // meters
	[Property] public float RandomYawJitterDeg { get; set; } = 25f;             // +/- around yaw

	// placement mask
	[Property] public bool AllowGrass { get; set; } = true;
	[Property] public bool AllowRock { get; set; } = false;
	[Property] public bool AllowDirt { get; set; } = true;
	[Property] public bool AllowSand { get; set; } = false;

	// material
	[Property] public Material GrassMaterial { get; set; }

	// safety / randomness
	[Property] public int MaxBladesPerChunk { get; set; } = 25000;
	[Property] public int Seed { get; set; } = 1337;

	private readonly Dictionary<(int, int), Chunk> _chunks = new();

	private sealed class Chunk
	{
		public (int cx, int cy) Key;
		public GameObject GO;
		public ModelRenderer MR;
		public int Stamp = int.MinValue;
		public bool Wanted = true;
	}

	[StructLayout( LayoutKind.Sequential )]
	private struct V
	{
		public Vector3 Position;
		public Vector3 Normal;
		public Vector4 Tangent;   // w = handedness
		public Vector2 TexCoord0;
		public Vector4 Color;     // r=speciesNorm
	}

	protected override void OnAwake()
	{
		if ( BuildAllOnAwake ) BuildAll();
	}

	[Button( "Rebuild All" )]
	public void BuildAll()
	{
		if ( Board is null || HeightMap is null )
		{
			Log.Warning( "GrassFoliageRendererCPU: missing Board/HeightMap" );
			return;
		}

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
				ch.Stamp = int.MinValue;
			}
	}

	protected override void OnUpdate()
	{
		if ( Board is null || HeightMap is null || HeightMap.Width == 0 ) return;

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
		uint h = 2166136261u, P = 16777619u;
		void Mix( uint v ) { h ^= v; h *= P; }

		Mix( (uint)cx ); Mix( (uint)cy );
		Mix( (uint)Seed );
		Mix( (uint)(TileSize * 1000) );
		Mix( (uint)(BladesPerTile * 1000) );
		Mix( (uint)SpeciesCount );
		Mix( (uint)(WidthRange.x * 1000) );
		Mix( (uint)(WidthRange.y * 1000) );
		Mix( (uint)(HeightRange.x * 1000) );
		Mix( (uint)(HeightRange.y * 1000) );
		Mix( (uint)(AllowGrass ? 1 : 0) | (uint)(AllowRock ? 2 : 0) | (uint)(AllowDirt ? 4 : 0) | (uint)(AllowSand ? 8 : 0) );

		int x0 = cx * ChunkSize, y0 = cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );
		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );

		for ( int y = y0; y < y1; y += 4 )
			for ( int x = x0; x < x1; x += 4 )
			{
				int sx = Math.Clamp( x, 0, hmW - 1 );
				int sy = Math.Clamp( y, 0, hmH - 1 );
				if( sx < 0 || sx >= hmW || sy < 0 || sy >= hmH )
					continue;
				Mix( (uint)(HeightMap.GetHeightClass( sx, sy ) * 97.0f) );
			}
		return unchecked((int)h);
	}

	private void BuildChunk( Chunk ch )
	{
		float ts = TileSize;

		if ( ch.GO == null || !ch.GO.IsValid )
			ch.GO = new GameObject( $"grasscpu_chunk_{ch.Key.cx}_{ch.Key.cy}" ) { Parent = GameObject };

		ch.GO.WorldRotation = Rotation.Identity;
		ch.GO.WorldScale = Vector3.One;
		ch.GO.WorldPosition = new Vector3( ch.Key.cx * ChunkSize * ts, ch.Key.cy * ChunkSize * ts, 0 );

		int x0 = ch.Key.cx * ChunkSize;
		int y0 = ch.Key.cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		int tilesX = x1 - x0;
		int tilesY = y1 - y0;
		if ( tilesX <= 0 || tilesY <= 0 )
		{
			ch.Wanted = false;
			var rend = ch.GO.GetComponent<ModelRenderer>();
			if ( rend != null ) rend.Model = null;
			return;
		}

		// Common params
		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );
		float layerBase = LayerZ * GameConstants.Map.LAYERHEIGHT;
	


		// ---------- PASS 1: COUNT ----------
		int bladeLimit = MaxBladesPerChunk;
		int bladeCount = 0;

		// Use the SAME RNG seed/order for both passes so Poisson draws match
		int passSeed = Hash( Seed, ch.Key.cx, ch.Key.cy );

		for ( int ty = 0; ty < tilesY && bladeCount < bladeLimit; ty++ )
		{
			for ( int tx = 0; tx < tilesX && bladeCount < bladeLimit; tx++ )
			{
				int gx = x0 + tx, gy = y0 + ty;
				int type = GetTileType( gx, gy );
				if ( !IsAllowed( type ) ) continue;

				var rng = new Random( Hash( passSeed, gx, gy ) ); // stable per tile
				int count = SamplePoisson( rng, BladesPerTile, 16 );

				int room = bladeLimit - bladeCount;
				if ( count > room ) count = room;
				bladeCount += count;
			}
		}

		if ( bladeCount <= 0 )
		{
			// Nothing to build → clear model
			var rend = ch.GO.GetComponent<ModelRenderer>() ?? ch.GO.AddComponent<ModelRenderer>();
			rend.Model = null;
			return;
		}

		// Allocate EXACT sizes (2 quads per blade => 8 verts, 12 indices)
		var vtx = new V[bladeCount * 8];
		var idx = new int[bladeCount * 12];

		// ---------- PASS 2: FILL ----------
		int vCount = 0, iCount = 0, bladesEmitted = 0;
		Vector3 bbMin = new Vector3( float.PositiveInfinity );
		Vector3 bbMax = new Vector3( float.NegativeInfinity );

		for ( int ty = 0; ty < tilesY && bladesEmitted < bladeCount; ty++ )
		{
			for ( int tx = 0; tx < tilesX && bladesEmitted < bladeCount; tx++ )
			{
				int gx = x0 + tx, gy = y0 + ty;
				int type = GetTileType( gx, gy );
				if ( !IsAllowed( type ) ) continue;

				// Same RNG as pass 1 for this tile
				var rng = new Random( Hash( passSeed, gx, gy ) );
				int count = SamplePoisson( rng, BladesPerTile, 16 );

				// Clamp to remaining space
				int remain = bladeCount - bladesEmitted;
				if ( count > remain ) count = remain;

				for ( int k = 0; k < count; k++ )
				{
					// jitter inside tile
					float jx = (float)rng.NextDouble();
					float jy = (float)rng.NextDouble();

					float wx = (tx + jx) * ts;
					float wy = (ty + jy) * ts;

					int sx = Math.Clamp( gx, 0, hmW - 1 );
					int sy = Math.Clamp( gy, 0, hmH - 1 );


					// convert to chunk-local Z (your chunk root sits at WorldPosition.z)
				
					float heightLevel = HeightMap.GetHeightClass( sx, sy );
					float z = heightLevel - ch.GO.WorldPosition.z;

					float width = MathX.Lerp( WidthRange.x, WidthRange.y, (float)rng.NextDouble() );
					float height = MathX.Lerp( HeightRange.x, HeightRange.y, (float)rng.NextDouble() );
					float yawBase = (float)rng.NextDouble() * 360f;
					float yawJit = (float)rng.NextDouble() * 2f * RandomYawJitterDeg - RandomYawJitterDeg;

					int speciesIdx = SpeciesCount <= 1 ? 0 : rng.Next( SpeciesCount );
					float speciesNorm = SpeciesCount <= 1 ? 0f : speciesIdx / (float)(SpeciesCount - 1);

					AddBladeCross(
						center: new Vector3( wx, wy, z ),
						width: width,
						height: height,
						yawDeg: yawBase + yawJit,
						speciesNorm: speciesNorm,
						ref vCount, ref iCount, vtx, idx,
						ref bbMin, ref bbMax
					);

					bladesEmitted++;
					if ( bladesEmitted >= bladeCount ) break;
				}
			}
		}

		Upload( ch, vtx, idx, bbMin, bbMax );
	}


	// --- geometry helpers ---

	private static void AddBladeCross(
		in Vector3 center, float width, float height, float yawDeg, float speciesNorm,
		ref int vCount, ref int iCount, V[] vtx, int[] idx,
		ref Vector3 bbMin, ref Vector3 bbMax )
	{
		float halfW = width * 0.5f;
		Vector3 upVec = Vector3.Up * height;

		// Two perpendicular rights in XY plane, rotated by yawDeg
		float rad = MathX.DegreeToRadian( yawDeg );
		float c = MathF.Cos( rad ), s = MathF.Sin( rad );
		Vector3 right1 = new Vector3( c, s, 0 ) * halfW;
		Vector3 right2 = new Vector3( -s, c, 0 ) * halfW;

		EmitCard( center, right1, upVec, speciesNorm, ref vCount, ref iCount, vtx, idx, ref bbMin, ref bbMax );
		EmitCard( center, right2, upVec, speciesNorm, ref vCount, ref iCount, vtx, idx, ref bbMin, ref bbMax );
	}

	private static void EmitCard(
		in Vector3 center, in Vector3 right, in Vector3 up, float speciesNorm,
		ref int vCount, ref int iCount, V[] vtx, int[] idx,
		ref Vector3 bbMin, ref Vector3 bbMax )
	{
		// 4 verts, CCW
		Vector3 a = center - right;        // bottom left
		Vector3 b = center + right;        // bottom right
		Vector3 c = b + up;                // top right
		Vector3 d = a + up;                // top left

		// Tangent along +U (a->b)
		Vector3 t = (b - a).Normal;
		Vector4 tangent = new Vector4( t.x, t.y, t.z, 1f );

		// Geometric normal
		Vector3 n = Vector3.Cross( (d - a), (b - a) ).Normal;

		int i0 = vCount;

		vtx[vCount++] = new V { Position = a, Normal = n, Tangent = tangent, TexCoord0 = new Vector2( 0, 0 ), Color = new Vector4( speciesNorm, 0, 0, 1 ) };
		vtx[vCount++] = new V { Position = b, Normal = n, Tangent = tangent, TexCoord0 = new Vector2( 1, 0 ), Color = new Vector4( speciesNorm, 0, 0, 1 ) };
		vtx[vCount++] = new V { Position = c, Normal = n, Tangent = tangent, TexCoord0 = new Vector2( 1, 1 ), Color = new Vector4( speciesNorm, 0, 0, 1 ) };
		vtx[vCount++] = new V { Position = d, Normal = n, Tangent = tangent, TexCoord0 = new Vector2( 0, 1 ), Color = new Vector4( speciesNorm, 0, 0, 1 ) };

		idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 1; idx[iCount++] = i0 + 2;
		idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 2; idx[iCount++] = i0 + 3;

		// expand bounds (chunk-local)
		bbMin = Vector3.Min( bbMin, a ); bbMin = Vector3.Min( bbMin, b );
		bbMin = Vector3.Min( bbMin, c ); bbMin = Vector3.Min( bbMin, d );
		bbMax = Vector3.Max( bbMax, a ); bbMax = Vector3.Max( bbMax, b );
		bbMax = Vector3.Max( bbMax, c ); bbMax = Vector3.Max( bbMax, d );
	}

	private void Upload( Chunk ch, V[] vtx, int[] idx, in Vector3 bbMin, in Vector3 bbMax )
	{
		if ( GrassMaterial == null )
			GrassMaterial = Material.Load( "materials/dev/reflectivity_30.vmat" );

		var mesh = new Mesh
		{
			Material = GrassMaterial,
			PrimitiveType = MeshPrimitiveType.Triangles,
			Bounds = new BBox( bbMin, bbMax ) // IMPORTANT: prevents frustum-culling to nothing
		};

		mesh.CreateVertexBuffer<V>( vtx.Length, new[]
		{
			new VertexAttribute(VertexAttributeType.Position, VertexAttributeFormat.Float32, 3),
			new VertexAttribute(VertexAttributeType.Normal,   VertexAttributeFormat.Float32, 3),
			new VertexAttribute(VertexAttributeType.Tangent,  VertexAttributeFormat.Float32, 4),
			new VertexAttribute(VertexAttributeType.TexCoord, VertexAttributeFormat.Float32, 2), // UV0
			new VertexAttribute(VertexAttributeType.Color,    VertexAttributeFormat.Float32, 4)
		} );
		mesh.CreateIndexBuffer( idx.Length );
		mesh.SetVertexBufferData<V>( vtx );
		mesh.SetIndexBufferData( idx );
		mesh.SetVertexRange( 0, vtx.Length );
		mesh.SetIndexRange( 0, idx.Length );

		var mb = new ModelBuilder().WithName( $"grasscpu_model_{ch.Key.cx}_{ch.Key.cy}" );
		mb.AddMesh( mesh );
		var model = mb.Create();

		ch.MR = ch.GO.GetComponent<ModelRenderer>() ?? ch.GO.AddComponent<ModelRenderer>();
		ch.MR.Model = model;

		if ( BuildColliderToo )
		{
			var mc = ch.GO.GetComponent<ModelCollider>() ?? ch.GO.AddComponent<ModelCollider>();
			var cmb = new ModelBuilder();
			var pos = new Vector3[vtx.Length];
			for ( int i = 0; i < vtx.Length; i++ ) pos[i] = vtx[i].Position;
			cmb.AddCollisionMesh( pos, idx );
			mc.Model = cmb.Create();
		}
	}

	// --- type/mask helpers ---
	private bool IsAllowed( int t )
		=> (t == 0 && AllowGrass) || (t == 1 && AllowRock) || (t == 2 && AllowDirt) || (t == 3 && AllowSand);

	private int GetTileType( int gx, int gy )
	{
		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );
		gx = Math.Clamp( gx, 0, hmW - 1 );
		gy = Math.Clamp( gy, 0, hmH - 1 );

		float hClass = HeightMap.GetHeightClass( gx, gy ); // 0..Levels-1
														   // Quartiles:
														   // If you have HeightMap.Levels, use that; otherwise assume 8 levels.
		float levels = (HeightMap.Levels > 0) ? HeightMap.Levels : 8f;
		float t = hClass / MathF.Max( 1f, levels - 1f );

		if ( t < 0.25f ) return 3; // sand
		if ( t < 0.50f ) return 0; // grass
		if ( t < 0.75f ) return 2; // dirt
		return 1;                  // rock
	}

	// --- misc helpers ---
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
		if ( lambda <= 0f ) return 0;
		double L = Math.Exp( -lambda );
		int k = 0; double p = 1.0;
		do { k++; p *= rng.NextDouble(); } while ( p > L && k < max );
		return Math.Max( 0, k - 1 );
	}
}

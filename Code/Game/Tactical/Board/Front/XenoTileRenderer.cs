using Sandbox;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

/// <summary>
/// XenoTileRenderer builds chunky, crisp, Xenonauts-like tiles as extruded cubes,
/// but encodes tile "look" (type) and "face kind" (top vs side) in VERTEX COLOR
/// so a single Shader Graph material can choose the right texture without submeshes.
/// 
/// VertexColor.r -> type index normalized: 0=Grass,1=Rock,2=Dirt,3=Sand  =>  type/3
/// VertexColor.g -> isTopFace (1.0 for the top quad, 0.0 for side quads)
/// VertexColor.b -> reserved (0)
/// VertexColor.a -> 1.0
/// 
/// Material attributes (set per chunk):
///   GrassTop, RockTop, DirtTop, SandTop
///   GrassSide, RockSide, DirtSide, SandSide
/// 
/// Shader Graph selects texture by reading Vertex Color and those attributes.
/// </summary>
public sealed class XenoTileRenderer : Component
{
	[Property] public Board Board { get; set; }
	[Property] public HeightClassMap HeightMap { get; set; }
	[Property] public float HeightScale { get; set; } = 1.0f;

	[Property] public Material TileMaterial { get; set; }

	// Top textures
	[Property] public Texture GrassTop { get; set; }
	[Property] public Texture RockTop { get; set; }
	[Property] public Texture DirtTop { get; set; }
	[Property] public Texture SandTop { get; set; }
	// Side textures (optional; if null, falls back to Top)
	[Property] public Texture GrassSide { get; set; }
	[Property] public Texture RockSide { get; set; }
	[Property] public Texture DirtSide { get; set; }
	[Property] public Texture SandSide { get; set; }

	[Property] public int ChunkSize = GameConstants.Map.CHUNKSIZE;
	[Property] public int LayerZ { get; set; } = 0;
	[Property] public float TileSize { get; set; } = 64.0f;
	[Property] public int BuildsPerFrame { get; set; } = 2;
	[Property] public bool BuildAllOnAwake { get; set; } = true;
	[Property] public bool BuildColliderToo { get; set; } = true;

	private readonly Dictionary<(int, int), Chunk> _chunks = new();

	public sealed class Chunk
	{
		public (int cx, int cy) Key;
		public GameObject GO;
		public ModelRenderer MR;
		public Model RenderModel;
		public int Stamp = int.MinValue;
		public bool Wanted = true;
		public Material MaterialInstance;
	}

	[StructLayout( LayoutKind.Sequential )]
	private struct TileVertex
	{
		public Vector3 Position;
		public Vector3 Normal;
		public Vector4 Tangent;
		public Vector2 TexCoord0;
		public Vector4 Color;
	}

	

	[Button( "Rebuild All" )]
	public void BuildAll()
	{
		if ( Board == null || HeightMap == null )
		{
			Log.Warning( "XenoTileRenderer: missing Board/HeightMap" );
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

	private void BuildChunk( Chunk ch )
	{
		float ts = TileSize;

		if ( ch.GO == null || !ch.GO.IsValid )
			ch.GO = new GameObject( $"xeno_tile_chunk_{ch.Key.cx}_{ch.Key.cy}" ) { Parent = GameObject };

		ch.GO.Tags.Add( "terrain" );

		int x0 = ch.Key.cx * ChunkSize;
		int y0 = ch.Key.cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		ch.GO.WorldPosition = new Vector3( x0 * ts, y0 * ts, 0f );
		ch.GO.WorldRotation = Rotation.Identity;
		ch.GO.WorldScale = Vector3.One;

		int tilesX = x1 - x0;
		int tilesY = y1 - y0;

		if ( tilesX <= 0 || tilesY <= 0 )
		{
			ch.Wanted = false;
			var mr0 = ch.GO?.GetComponent<ModelRenderer>();
			if ( mr0 != null ) mr0.Model = null;
			return;
		}

		const int VERTS_PER_TILE = 20; // 5 quads
		const int IDX_PER_TILE = 30; // 10 triangles

		int totalTiles = tilesX * tilesY;
		long needVertsL = (long)totalTiles * VERTS_PER_TILE;
		long needIdxL = (long)totalTiles * IDX_PER_TILE;

		if ( needVertsL > int.MaxValue || needIdxL > int.MaxValue )
		{
			Log.Error( $"Chunk {ch.Key} too large to allocate ({needVertsL} verts / {needIdxL} idx)" );
			return;
		}

		int maxVerts = (int)needVertsL;
		int maxIdx = (int)needIdxL;

		var vtx = new TileVertex[maxVerts];
		var idx = new int[maxIdx];
		int vCount = 0, iCount = 0;

		// Emit a single quad with type + faceKind encoded in Color
		void EmitQuad( Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal, int typeIndex, bool isTopFace )
		{
			int i0 = vCount;

			// build tangent from UV mapping: U goes a->b, V goes a->d
			Vector3 t = (b - a).Normal;           // tangent = +U direction in object space
												  // You can compute bitangent if you want, but only tangent.xyz and a sign are needed.
			float tangentW = 1f;                  // flip to -1 if your normal maps’ Y looks inverted

			float typeNorm = Math.Clamp( typeIndex, 0, 3 ) / 3f;
			float topFlag = isTopFace ? 1f : 0f;
			Vector4 color = new Vector4( typeNorm, topFlag, 0f, 1f );

			Vector4 tangent = new Vector4( t.x, t.y, t.z, tangentW );

			vtx[vCount++] = new TileVertex { Position = a, Normal = normal, Tangent = tangent, TexCoord0 = new Vector2( 0, 0 ), Color = color };
			vtx[vCount++] = new TileVertex { Position = b, Normal = normal, Tangent = tangent, TexCoord0 = new Vector2( 1, 0 ), Color = color };
			vtx[vCount++] = new TileVertex { Position = c, Normal = normal, Tangent = tangent, TexCoord0 = new Vector2( 1, 1 ), Color = color };
			vtx[vCount++] = new TileVertex { Position = d, Normal = normal, Tangent = tangent, TexCoord0 = new Vector2( 0, 1 ), Color = color };

			idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 1; idx[iCount++] = i0 + 2;
			idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 2; idx[iCount++] = i0 + 3;
		}

		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );

		for ( int ty = 0; ty < tilesY; ty++ )
		{
			for ( int txi = 0; txi < tilesX; txi++ )
			{
				int gx = x0 + txi;
				int gy = y0 + ty;

				// Clamp samples
				int sx = Math.Clamp( gx, 0, hmW - 1 );
				int sy = Math.Clamp( gy, 0, hmH - 1 );
				if( sx < 0 || sy < 0 || sx >= hmW || sy >= hmH )
					continue;
				float heightLevel = HeightMap.GetHeightClass( sx, sy );

				float layerBase = LayerZ * GameConstants.Map.LAYERHEIGHT;
				float topHeight = HeightMap.GetTileTopZ( gx, gy, LayerZ );
				float baseHeight = HeightClassMap.GetLayerBaseZ( LayerZ );

				int type = GetTileType( gx, gy );

				float wx = txi * ts;
				float wy = ty * ts;

				Vector3 tl = new Vector3( wx, wy + ts, topHeight );
				Vector3 tr = new Vector3( wx + ts, wy + ts, topHeight );
				Vector3 br = new Vector3( wx + ts, wy, topHeight );
				Vector3 bl = new Vector3( wx, wy, topHeight );
				
				// Top face (up)
				EmitQuad( tl, bl, br, tr, Vector3.Up, type, isTopFace: true );

				// Bottom ring
				Vector3 blb = new Vector3( bl.x, bl.y, baseHeight );
				Vector3 brb = new Vector3( br.x, br.y, baseHeight );
				Vector3 trb = new Vector3( tr.x, tr.y, baseHeight );
				Vector3 tlb = new Vector3( tl.x, tl.y, baseHeight );

				// Sides (isTopFace=false)
				// South (-Y): order for CCW frontface
				EmitQuad( brb, br, bl, blb, new Vector3( 0, -1, 0 ), type, false );
				// East (+X)
				EmitQuad( trb, tr, br, brb, new Vector3( 1, 0, 0 ), type, false );
				// North (+Y)
				EmitQuad( tlb, tl, tr, trb, new Vector3( 0, 1, 0 ), type, false );
				// West (-X)
				EmitQuad( blb, bl, tl, tlb, new Vector3( -1, 0, 0 ), type, false );
			}
		}

		// Bounds
		Vector3 bbMin = new Vector3( float.PositiveInfinity );
		Vector3 bbMax = new Vector3( float.NegativeInfinity );
		for ( int i = 0; i < vCount; i++ )
		{
			bbMin = Vector3.Min( bbMin, vtx[i].Position );
			bbMax = Vector3.Max( bbMax, vtx[i].Position );
		}

		Array.Resize( ref vtx, vCount );
		Array.Resize( ref idx, iCount );

		UploadMesh( ch, vtx, idx, bbMin, bbMax );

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

	private void UploadMesh( Chunk ch, TileVertex[] vtx, int[] idx, in Vector3 bbMin, in Vector3 bbMax )
	{
		if ( TileMaterial == null )
			TileMaterial = Material.Load( "materials/dev/reflectivity_30.vmat" );

		if ( vtx == null || idx == null || vtx.Length < 3 || idx.Length < 3 )
		{
			ch.MR = ch.GO.GetComponent<ModelRenderer>() ?? ch.GO.AddComponent<ModelRenderer>();
			ch.MR.Model = null;
			ch.RenderModel = null;
			return;
		}

		var mesh = new Mesh
		{
			Material = TileMaterial,
			PrimitiveType = MeshPrimitiveType.Triangles,
			Bounds = new BBox( bbMin, bbMax )
		};

		mesh.CreateVertexBuffer<TileVertex>( vtx.Length,
			new[]
			{
				new VertexAttribute(VertexAttributeType.Position, VertexAttributeFormat.Float32, 3),
				new VertexAttribute(VertexAttributeType.Normal,   VertexAttributeFormat.Float32, 3),
				new VertexAttribute(VertexAttributeType.Tangent,  VertexAttributeFormat.Float32, 4),
				new VertexAttribute(VertexAttributeType.TexCoord, VertexAttributeFormat.Float32, 2),
				new VertexAttribute(VertexAttributeType.Color,    VertexAttributeFormat.Float32, 4)
			}
		);

		mesh.CreateIndexBuffer( idx.Length );
		mesh.SetVertexBufferData<TileVertex>( vtx );
		mesh.SetIndexBufferData( idx );
		mesh.SetVertexRange( 0, vtx.Length );
		mesh.SetIndexRange( 0, idx.Length );

		var mb = new ModelBuilder().WithName( $"xeno_tile_model_{ch.Key.cx}_{ch.Key.cy}" );
		mb.AddMesh( mesh );
		var model = mb.Create();

		ch.MR = ch.GO.GetComponent<ModelRenderer>() ?? ch.GO.AddComponent<ModelRenderer>();
		ch.MR.Model = model;
		ch.RenderModel = model;
		if ( ch.MaterialInstance == null )
			ch.MaterialInstance = TileMaterial.CreateCopy();   // copy so params/textures are per-chunk

		ch.MR.MaterialOverride = ch.MaterialInstance;          // use the per-chunk material
		PushShaderParams( ch );
	}

	public Material GetChunkMaterial( int cx, int cy )
	{
		if ( _chunks.TryGetValue( (cx, cy), out var ch ) && ch?.MR != null )
		{
			// Ensure model exists; if it hasn't been built yet, force a build
			if ( ch.MaterialInstance == null )
			{
				BuildChunk( ch );
			}
			return ch.MaterialInstance;
		}
		Log.Info( "GetChunkMaterial: Chunk mat null." );
		return null;
	}

	private int GetChunkStamp( int cx, int cy )
	{
		if ( HeightMap == null || HeightMap.Width == 0 ) return 0;

		int x0 = cx * ChunkSize;
		int y0 = cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		int hmW = Math.Max( 1, HeightMap.Width );
		int hmH = Math.Max( 1, HeightMap.Length );

		uint h = 2166136261u, P = 16777619u;

		for ( int y = y0; y < y1; y += 4 )
		{
			for ( int x = x0; x < x1; x += 4 )
			{
				int sx = Math.Clamp( x, 0, hmW - 1 );
				int sy = Math.Clamp( y, 0, hmH - 1 );

				uint v = HeightMap.GetHeightClass( sx, sy );
				int t = GetTileType( sx, sy );

				h ^= v; h *= P;
				h ^= (uint)t; h *= P;
				h ^= (uint)x; h *= P;
				h ^= (uint)y; h *= P;
			}
		}

		h ^= (uint)LayerZ; h *= P;
		return unchecked((int)h);
	}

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

	private void PushShaderParams( Chunk ch )
	{
		var so = ch.MR?.SceneObject;
		if ( so == null || Board == null ) return;

		// Bind textures (fallback: if side is null, reuse top)
		if ( GrassTop != null && GrassTop.IsValid ) so.Attributes.Set( "GrassTop", GrassTop );
		if ( RockTop != null && RockTop.IsValid ) so.Attributes.Set( "RockTop", RockTop );
		if ( DirtTop != null && DirtTop.IsValid ) so.Attributes.Set( "DirtTop", DirtTop );
		if ( SandTop != null && SandTop.IsValid ) so.Attributes.Set( "SandTop", SandTop );

		so.Attributes.Set( "GrassSide", (GrassSide != null && GrassSide.IsValid) ? GrassSide : GrassTop );
		so.Attributes.Set( "RockSide", (RockSide != null && RockSide.IsValid) ? RockSide : RockTop );
		so.Attributes.Set( "DirtSide", (DirtSide != null && DirtSide.IsValid) ? DirtSide : DirtTop );
		so.Attributes.Set( "SandSide", (SandSide != null && SandSide.IsValid) ? SandSide : SandTop );

		// Basic UV scale/offset (world-locked mapping helpers if you want them)
		float worldSizeX = MathF.Max( 1f, Board.Width * TileSize );
		float worldSizeY = MathF.Max( 1f, Board.Length * TileSize );
		Vector2 uvScale = new Vector2( 1f / worldSizeX, 1f / worldSizeY );

		Vector2 chunkWorld = new Vector2( ch.GO.WorldPosition.x, ch.GO.WorldPosition.y );
		Vector2 uvOffset = new Vector2( chunkWorld.x / worldSizeX, chunkWorld.y / worldSizeY );

		so.Attributes.Set( "WorldToHM_UVScale", uvScale );
		so.Attributes.Set( "WorldToCTRL_UVScale", uvScale );
		so.Attributes.Set( "WorldToROAD_UVScale", uvScale );

		so.Attributes.Set( "HM_UV_Offset", uvOffset );
		so.Attributes.Set( "CTRL_UV_Offset", uvOffset );
		so.Attributes.Set( "ROAD_UV_Offset", uvOffset );

		so.Attributes.Set( "MacroMeters", 32f );
		so.Attributes.Set( "MacroStrength", 0.15f );
	}
}

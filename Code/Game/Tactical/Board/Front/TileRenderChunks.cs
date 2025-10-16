using Sandbox;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Sandbox.Internal.IControlSheet;

public sealed class TerrainRenderChunks : Component
{
	[Property] public Board Board { get; set; }
	[Property] public HeightClassMap HeightMap { get; set; }

	// Optional runtime height image for materials
	[Property] private Texture _heightTex;
	[Property] private Texture _controlTex;
	[Property] private Texture _roadTex;
	[Property] private Texture _macroTex;

	private bool _auxMapsBuilt = false; // build once lazily

	private int _heightTexStamp = int.MinValue;

	// Layout
	[Property] public int LayerZ { get; set; } = 0;
	[Property] public int ChunkSize { get; set; } = 64;

	// Visuals
	[Property] public Material TerrainMaterial { get; set; }
	[Property] public float UvWorldScale { get; set; } = 4.0f;
	[Property] public bool SmoothTopNormals { get; set; } = false; // false = crisp tile look

	// Perf
	[Property] public int BuildsPerFrame { get; set; } = 2;
	[Property] public bool BuildAllOnAwake { get; set; } = true;

	// Picking / physics
	[Property] public bool BuildColliderToo { get; set; } = true;

	private readonly Dictionary<(int, int), Chunk> _chunks = new();

	protected override void OnAwake()
	{
		//if ( BuildAllOnAwake ) BuildAll();
	}

	[Button( "Rebuild All" )]
	public void BuildAll()
	{
		if ( Board == null || HeightMap == null )
		{
			Log.Warning( "TerrainRenderChunks: missing Board/HeightMap" );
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
			}
	}

	protected override void OnUpdate()
	{
		if ( Board == null || HeightMap == null ) return;

		EnsureHeightTextureUploaded();
		EnsureAuxMapsBuilt();

		int built = 0;
		foreach ( var kv in _chunks )
		{
			if ( built >= BuildsPerFrame ) break;
			var ch = kv.Value;
			if ( !ch.Wanted ) continue;

			int stamp = GetChunkStamp( ch.Key.cx, ch.Key.cy );
			if ( ch.GO == null || !ch.GO.IsValid || stamp != ch.Stamp )
			{
				BuildChunkOnePass( ch );
				ch.Stamp = stamp;
				built++;
			}
		}
	}

	// ============================================================
	// One-pass mesher: compute verts from tile origins & write once
	// ============================================================
	// ============================================================
	// Heightmap-style mesher (shared-vertex grid + skirts)
	// - Top: shared vertices (nx * ny) with CCW triangles
	// - Skirts: quads where neighbor tile is lower
	// ============================================================
	private void BuildChunkOnePass( Chunk ch )
	{
		float ts = GameConstants.Map.TILESIZE;
		float zBase = LayerZ * GameConstants.Map.LAYERHEIGHT;

		// Ensure GO
		if ( ch.GO == null || !ch.GO.IsValid )
			ch.GO = new GameObject( $"terrain_render_{ch.Key.cx}_{ch.Key.cy}" ) { Parent = GameObject };
		ch.GO.Tags.Add( "terrain" );

		// Chunk extents in tile coords
		int x0 = ch.Key.cx * ChunkSize;
		int y0 = ch.Key.cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		// world placement (XY; z authored in vertices)
		ch.GO.WorldPosition = new Vector3( x0 * ts, y0 * ts, zBase );
		ch.GO.WorldRotation = Rotation.Identity;
		ch.GO.WorldScale = Vector3.One;

		[MethodImpl( MethodImplOptions.AggressiveInlining )]
		float TileH( int gx, int gy )
		{
			gx = Math.Clamp( gx, 0, Board.Width - 1 );
			gy = Math.Clamp( gy, 0, Board.Length - 1 );
			return HeightMap.GetHeightClass( gx, gy ) * GameConstants.Map.LAYERHEIGHT;
		}

		// Grid size (shared vertices): (tilesX+1) x (tilesY+1)
		int tilesX = x1 - x0;
		int tilesY = y1 - y0;
		int nx = tilesX + 1;
		int ny = tilesY + 1;

		// --- Build the top vertex grid (shared) ---
		// Rule: vertex height = MAX of incident tile heights (prevents cracks).
		// Plateaus (same height neighbors) flatten naturally.
		var topPos = new Vector3[nx * ny];
		var topNorm = new Vector3[nx * ny]; // will fill after indices (or flat-up)
		var topUV = new Vector2[nx * ny];

		[MethodImpl( MethodImplOptions.AggressiveInlining )]
		int VIndex( int ix, int iy ) => ix + iy * nx;

		float s = UvWorldScale / ts;

		for ( int iy = 0; iy < ny; iy++ )
		{
			for ( int ix = 0; ix < nx; ix++ )
			{
				// Corner in world (local-to-chunk)
				float wx = ix * ts;
				float wy = iy * ts;

				// Incident tiles around this grid corner:
				int gxL = x0 + ix - 1;
				int gxR = x0 + ix;
				int gyB = y0 + iy - 1;
				int gyT = y0 + iy;

				float h00 = TileH( gxR, gyT ); // current quadrant (SE of corner)
				float h10 = TileH( gxL, gyT ); // SW
				float h01 = TileH( gxR, gyB ); // NE
				float h11 = TileH( gxL, gyB ); // NW

				float hV = MathF.Max( MathF.Max( h00, h10 ), MathF.Max( h01, h11 ) );

				int vi = VIndex( ix, iy );
				topPos[vi] = new Vector3( wx, wy, hV );
				topUV[vi] = new Vector2( wx * s, wy * s );
			}
		}

		// --- Build index buffer for the top surface (two tris per cell, CCW) ---
		int topTris = tilesX * tilesY * 2;
		int topIdxCount = topTris * 3;

		// We'll add skirts after top; preallocate a generous buffer and track counts.
		// Worst-case skirts: each tile emits at most 4 edges -> 4 quads -> 8 tris.
		int maxSkirtQuads = tilesX * tilesY * 2; // heuristic
		int maxIdx = topIdxCount + maxSkirtQuads * 6;
		int maxVtx = nx * ny + maxSkirtQuads * 4;

		var vtx = new TerrainVertex[maxVtx];
		var idx = new int[maxIdx];
		int vCount = 0, iCount = 0;

		// Upload top vertices first (we'll fill normals later)
		for ( int i = 0; i < topPos.Length; i++ )
		{
			vtx[vCount++] = new TerrainVertex
			{
				Position = topPos[i],
				Normal = Vector3.Up, // placeholder; fix below
				Tangent = new Vector4( 1, 0, 0, 1 ),
				TexCoord0 = topUV[i],
				Color = Color.White
			};
		}

		[MethodImpl( MethodImplOptions.AggressiveInlining )]
		void EmitTri( int a, int b, int c )
		{
			idx[iCount++] = a;
			idx[iCount++] = b;
			idx[iCount++] = c;
		}

		// Build top indices (CCW in +X,+Y plane)
		for ( int y = 0; y < tilesY; y++ )
		{
			for ( int x = 0; x < tilesX; x++ )
			{
				int v00 = VIndex( x, y );
				int v10 = VIndex( x + 1, y );
				int v01 = VIndex( x, y + 1 );
				int v11 = VIndex( x + 1, y + 1 );

				// Two triangles: (v00, v10, v11) and (v00, v11, v01) — CCW
				EmitTri( v00, v10, v11 );
				EmitTri( v00, v11, v01 );
			}
		}

		// Compute normals for the top (either flat-up or smooth from triangles)
		if ( SmoothTopNormals )
		{
			// Average face normals per vertex
			Array.Fill( topNorm, Vector3.Zero );
			for ( int t = 0; t < topIdxCount; t += 3 )
			{
				int ia = idx[t], ib = idx[t + 1], ic = idx[t + 2];
				var a = vtx[ia].Position; var b = vtx[ib].Position; var c = vtx[ic].Position;
				var n = Vector3.Cross( b - a, c - a );
				if ( n.LengthSquared > 1e-12f ) n = n.Normal; else n = Vector3.Up;
				topNorm[ia] += n; topNorm[ib] += n; topNorm[ic] += n;
			}
			for ( int i = 0; i < topNorm.Length; i++ )
			{
				var n = topNorm[i];
				if ( n.LengthSquared > 1e-12f ) n = n.Normal; else n = Vector3.Up;
				vtx[i].Normal = n;
				// crude tangent aligned with U
				vtx[i].Tangent = new Vector4( 1, 0, 0, 1 );
			}
		}
		else
		{
			// Crisp tile look
			for ( int i = 0; i < topNorm.Length; i++ ) vtx[i].Normal = Vector3.Up;
		}

		// --- Skirts (vertical walls) where neighbor tile is lower ---
		// We compare *tile centers* (step-style terrain). If neighbor is lower,
		// we extrude a vertical quad along that shared edge. This eliminates holes
		// and keeps flat plateaus where heights match.
		[MethodImpl( MethodImplOptions.AggressiveInlining )]
		void EmitQuad( Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 faceN )
		{
			int i0 = vCount;
			var sFace = (MathF.Abs( faceN.z ) >= MathF.Max( MathF.Abs( faceN.x ), MathF.Abs( faceN.y ) )) ?  // top/bottom (rare)
						new Vector4( 1, 0, 0, 1 ) :
						(MathF.Abs( faceN.x ) >= MathF.Abs( faceN.y )) ? new Vector4( 0, 1, 0, 1 ) : new Vector4( 1, 0, 0, 1 );

			vtx[vCount++] = new TerrainVertex { Position = a, Normal = faceN, Tangent = sFace, TexCoord0 = new Vector2( a.y * s, a.z * s ), Color = Color.White };
			vtx[vCount++] = new TerrainVertex { Position = b, Normal = faceN, Tangent = sFace, TexCoord0 = new Vector2( b.y * s, b.z * s ), Color = Color.White };
			vtx[vCount++] = new TerrainVertex { Position = c, Normal = faceN, Tangent = sFace, TexCoord0 = new Vector2( c.y * s, c.z * s ), Color = Color.White };
			vtx[vCount++] = new TerrainVertex { Position = d, Normal = faceN, Tangent = sFace, TexCoord0 = new Vector2( d.y * s, d.z * s ), Color = Color.White };

			// CCW (a,b,c) (a,c,d)
			idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 1; idx[iCount++] = i0 + 2;
			idx[iCount++] = i0 + 0; idx[iCount++] = i0 + 2; idx[iCount++] = i0 + 3;
		}

		// For each cell edge, compare tile heights and emit one wall from high to low.
		for ( int y = 0; y < tilesY; y++ )
		{
			for ( int x = 0; x < tilesX; x++ )
			{
				float hC = TileH( x0 + x, y0 + y );

				// East edge: between (x,y) and (x+1,y)
				if ( x + 1 < tilesX )
				{
					float hE = TileH( x0 + x + 1, y0 + y );
					if ( hC > hE + 1e-5f )
					{
						// Two top vertices on this vertical edge (shared grid)
						int v0 = VIndex( x + 1, y );     // bottom of edge in grid space
						int v1 = VIndex( x + 1, y + 1 );   // top of edge in grid space
						var aTop = topPos[v1]; // (x+1, y+1)
						var bTop = topPos[v0]; // (x+1, y)
						var bBot = new Vector3( bTop.x, bTop.y, hE );
						var aBot = new Vector3( aTop.x, aTop.y, hE );
						// Outward normal points +X (to the low side)
						EmitQuad( aTop, bTop, bBot, aBot, new Vector3( 1, 0, 0 ) );
					}
					else if ( hE > hC + 1e-5f )
					{
						// Neighbor is higher; let that cell emit its wall to us.
					}
				}

				// North edge: between (x,y) and (x,y+1)
				if ( y + 1 < tilesY )
				{
					float hN = TileH( x0 + x, y0 + y + 1 );
					if ( hC > hN + 1e-5f )
					{
						int v0 = VIndex( x, y + 1 );
						int v1 = VIndex( x + 1, y + 1 );
						var aTop = topPos[v1]; // (x+1, y+1)
						var bTop = topPos[v0]; // (x,   y+1)
						var bBot = new Vector3( bTop.x, bTop.y, hN );
						var aBot = new Vector3( aTop.x, aTop.y, hN );
						// Outward normal points +Y (to the low side)
						EmitQuad( aTop, bTop, bBot, aBot, new Vector3( 0, 1, 0 ) );
					}
				}

				// West edge: x==0 boundary (compare outside chunk to avoid holes)
				if ( x == 0 )
				{
					float hW = TileH( x0 + x - 1, y0 + y );
					if ( hC > hW + 1e-5f )
					{
						int v0 = VIndex( 0, y );
						int v1 = VIndex( 0, y + 1 );
						var aTop = topPos[v0]; // (x, y)
						var bTop = topPos[v1]; // (x, y+1)
						var bBot = new Vector3( bTop.x, bTop.y, hW );
						var aBot = new Vector3( aTop.x, aTop.y, hW );
						// Outward normal points -X
						EmitQuad( aTop, bTop, bBot, aBot, new Vector3( -1, 0, 0 ) );
					}
				}

				// South edge: y==0 boundary
				if ( y == 0 )
				{
					float hS = TileH( x0 + x, y0 + y - 1 );
					if ( hC > hS + 1e-5f )
					{
						int v0 = VIndex( x, 0 );
						int v1 = VIndex( x + 1, 0 );
						var aTop = topPos[v0]; // (x,   y)
						var bTop = topPos[v1]; // (x+1, y)
						var bBot = new Vector3( bTop.x, bTop.y, hS );
						var aBot = new Vector3( aTop.x, aTop.y, hS );
						// Outward normal points -Y
						EmitQuad( aTop, bTop, bBot, aBot, new Vector3( 0, -1, 0 ) );
					}
				}
			}
		}

		// --- finalize & upload ---
		// compute bounds
		Vector3 bbMin = new( float.PositiveInfinity );
		Vector3 bbMax = new( float.NegativeInfinity );
		for ( int i = 0; i < vCount; i++ )
		{
			bbMin = Vector3.Min( bbMin, vtx[i].Position );
			bbMax = Vector3.Max( bbMax, vtx[i].Position );
		}

		Array.Resize( ref vtx, vCount );
		Array.Resize( ref idx, iCount );
		UploadChunkMesh( ch, vtx, idx, bbMin, bbMax );

		// Collider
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


	// ===================== Upload ======================
	private void UploadChunkMesh( Chunk ch, TerrainVertex[] vtx, int[] idx, in Vector3 bbMin, in Vector3 bbMax )
	{
		if ( TerrainMaterial == null )
			TerrainMaterial = Material.Load( "materials/dev/reflectivity_30.vmat" );

		if ( vtx == null || idx == null || vtx.Length < 3 || idx.Length < 3 )
		{
			ch.MR = ch.GO.GetComponent<ModelRenderer>() ?? ch.GO.AddComponent<ModelRenderer>();
			ch.MR.Model = null;
			ch.RenderModel = null;
			return;
		}

		var mesh = new Mesh
		{
			Material = TerrainMaterial,
			PrimitiveType = MeshPrimitiveType.Triangles,
			Bounds = new BBox( bbMin, bbMax )
		};

		mesh.CreateVertexBuffer<TerrainVertex>(
			vtx.Length,
			new[]
			{
				new VertexAttribute(VertexAttributeType.Position,  VertexAttributeFormat.Float32, 3),
				new VertexAttribute(VertexAttributeType.Normal,    VertexAttributeFormat.Float32, 3),
				new VertexAttribute(VertexAttributeType.Tangent,   VertexAttributeFormat.Float32, 4),
				new VertexAttribute(VertexAttributeType.TexCoord,  VertexAttributeFormat.Float32, 2),
				new VertexAttribute(VertexAttributeType.Color,     VertexAttributeFormat.Float32, 4)
			}
		);
		mesh.CreateIndexBuffer( idx.Length );
		mesh.SetVertexBufferData<TerrainVertex>( vtx );
		mesh.SetIndexBufferData( idx );
		mesh.SetVertexRange( 0, vtx.Length );
		mesh.SetIndexRange( 0, idx.Length );

		var mb = new ModelBuilder().WithName( $"terrain_chunk_{ch.Key.cx}_{ch.Key.cy}" );
		mb.AddMesh( mesh );
		var model = mb.Create();

		ch.MR = ch.GO.GetComponent<ModelRenderer>() ?? ch.GO.AddComponent<ModelRenderer>();
		ch.MR.Model = model;
		ch.RenderModel = model;

		PushShaderParamsTo( ch );
	}

	// ===================== Height image (optional) ======================
	private void EnsureHeightTextureUploaded()
	{
		if ( HeightMap == null || HeightMap.Width <= 0 || HeightMap.Length <= 0 ) return;

		int w = HeightMap.Width, h = HeightMap.Length;
		int stamp = ComputeHeightStampGlobal();

		bool needCreate = _heightTex == null || !_heightTex.IsValid || _heightTex.Width != w || _heightTex.Height != h;
		if ( needCreate )
		{
			_heightTex?.Dispose();
			_heightTex = Texture.Create( w, h ).WithFormat( ImageFormat.RGBA8888 ).Finish();
		}

		if ( stamp != _heightTexStamp || needCreate )
		{
			int pixels = w * h;
			var rgba = new byte[pixels * 4];
			for ( int y = 0; y < h; y++ )
				for ( int x = 0; x < w; x++ )
				{
					int idx = y * w + x;
					byte cls = HeightMap.HeightClass[idx];
					int o = idx * 4;
					rgba[o + 0] = cls; rgba[o + 1] = 0; rgba[o + 2] = 0; rgba[o + 3] = 255;
				}
			_heightTex.Update( rgba );
			_heightTexStamp = stamp;
		}
	}

	private void EnsureAuxMapsBuilt()
	{
		if ( _auxMapsBuilt ) return;

		// Choose a convenient size; shader scale is set world-locked so any size works.
		int w = Math.Max( 512, HeightMap?.Width ?? 512 );
		int h = Math.Max( 512, HeightMap?.Length ?? 512 );

		// CONTROL (R=grass, G=rock, B=dirt, A=sand)
		if ( _controlTex == null || !_controlTex.IsValid || _controlTex.Width != w || _controlTex.Height != h )
			_controlTex = Texture.Create( w, h ).WithFormat( ImageFormat.RGBA8888 ).Finish();

		{
			var data = new byte[w * h * 4];
			for ( int y = 0; y < h; y++ )
			{
				float v = (float)y / (h - 1);
				for ( int x = 0; x < w; x++ )
				{
					float u = (float)x / (w - 1);
					int o = (y * w + x) * 4;

					// Grass (R): stronger bottom-left -> fades out
					float grass = Math.Clamp( 1.2f - MathF.Sqrt( (u) * (u) + (v) * (v) ) * 1.6f, 0f, 1f );

					// Rock (G): bias to top-left + vertical slope-ish mask
					float rock = Math.Clamp( ((-v + u) * 0.5f + 0.4f), 0f, 1f ) * Math.Clamp( (v + 0.2f) * 1.6f, 0f, 1f );

					// Dirt (B): central horizontal band
					float vv = (v - 0.5f) * 3.0f;
					float dirt = Math.Clamp( MathF.Exp( -(vv * vv) ) * 1.2f - 0.1f, 0f, 1f );

					// Sand (A): near bottom edge
					float sand = Math.Clamp( (1.0f - v + 0.2f) * 1.4f, 0f, 1f );

					data[o + 0] = (byte)(grass * 255f);
					data[o + 1] = (byte)(rock * 255f);
					data[o + 2] = (byte)(dirt * 255f);
					data[o + 3] = (byte)(sand * 255f);
				}
			}
			_controlTex.Update( data );
		}

		// ROAD (R=road, G=shoulder)
		if ( _roadTex == null || !_roadTex.IsValid || _roadTex.Width != w || _roadTex.Height != h )
			_roadTex = Texture.Create( w, h ).WithFormat( ImageFormat.RGBA8888 ).Finish();

		{
			var data = new byte[w * h * 4];
			float roadHalf = 8.0f / h;   // ~8 px at 512
			float shldrHalf = 20.0f / h;  // ~20 px at 512

			for ( int y = 0; y < h; y++ )
			{
				float v = (float)y / (h - 1);
				for ( int x = 0; x < w; x++ )
				{
					float u = (float)x / (w - 1);
					int o = (y * w + x) * 4;

					// Curvy centerline
					float yCenter = 0.5f + 0.3f * MathF.Sin( 2.0f * MathF.PI * 1.2f * u ) * (0.6f - MathF.Abs( 0.5f - u ));
					float d = MathF.Abs( v - yCenter );

					// Smooth masks
					float road = Math.Clamp( 1.0f - d / roadHalf, 0f, 1f );
					float shoulder = Math.Clamp( 1.0f - d / shldrHalf, 0f, 1f );

					data[o + 0] = (byte)(road * 255f);  // R
					data[o + 1] = (byte)(shoulder * 255f);  // G
					data[o + 2] = 0;                        // B
					data[o + 3] = 255;                      // A
				}
			}
			_roadTex.Update( data );
		}

		// MACRO (big low-frequency color blotches)
		if ( _macroTex == null || !_macroTex.IsValid || _macroTex.Width != w || _macroTex.Height != h )
			_macroTex = Texture.Create( w, h ).WithFormat( ImageFormat.RGBA8888 ).Finish();

		{
			var data = new byte[w * h * 4];
			// Simple 3-lobe blotches via low-frequency sines; tweak to taste.
			for ( int y = 0; y < h; y++ )
			{
				float v = (float)y / (h - 1);
				for ( int x = 0; x < w; x++ )
				{
					float u = (float)x / (w - 1);
					int o = (y * w + x) * 4;

					float a = 0.5f + 0.5f * MathF.Sin( u * 5.0f + v * 3.1f );
					float b = 0.5f + 0.5f * MathF.Sin( u * 2.0f + v * 1.7f + 1.57f );
					float c = 0.5f + 0.5f * MathF.Sin( u * 1.0f + v * 2.6f + 3.14f );

					// Map into earthy palette
					float r = a * 0.95f + b * 0.75f + c * 0.55f;
					float g = a * 0.92f + b * 0.80f + c * 0.50f;
					float bcol = a * 0.88f + b * 0.65f + c * 0.42f;

					r = Math.Clamp( r * 0.33f, 0f, 1f );
					g = Math.Clamp( g * 0.33f, 0f, 1f );
					bcol = Math.Clamp( bcol * 0.33f, 0f, 1f );

					data[o + 0] = (byte)(r * 255f);
					data[o + 1] = (byte)(g * 255f);
					data[o + 2] = (byte)(bcol * 255f);
					data[o + 3] = 255;
				}
			}
			_macroTex.Update( data );
		}

		_auxMapsBuilt = true;
	}


	private int ComputeHeightStampGlobal()
	{
		if ( HeightMap == null ) return 0;
		int w = HeightMap.Width, h = HeightMap.Length;
		uint hash = 2166136261u, P = 16777619u;

		for ( int y = 0; y < h; y += 4 )
			for ( int x = 0; x < w; x += 4 )
			{
				byte v = HeightMap.HeightClass[y * w + x];
				hash ^= v; hash *= P;
				hash ^= (uint)((x << 16) ^ y); hash *= P;
			}

		hash ^= (uint)w; hash *= P;
		hash ^= (uint)h; hash *= P;
		hash ^= (uint)(BitConverter.SingleToInt32Bits( HeightMap.MetersPerLevel )); hash *= P;
		return unchecked((int)hash);
	}

	private void PushShaderParamsTo( Chunk ch )
	{
		var so = ch.MR?.SceneObject;
		if ( so == null || Board == null ) return;

		float ts = GameConstants.Map.TILESIZE;
		float worldSizeX = MathF.Max( 1f, Board.Width * ts );
		float worldSizeY = MathF.Max( 1f, Board.Length * ts );

		// Set textures if available
		if ( _heightTex != null && _heightTex.IsValid ) so.Attributes.Set( "HeightImage", _heightTex );
		if ( _controlTex != null && _controlTex.IsValid ) so.Attributes.Set( "ControlImage", _controlTex );
		if ( _roadTex != null && _roadTex.IsValid ) so.Attributes.Set( "RoadImage", _roadTex );
		if ( _macroTex != null && _macroTex.IsValid ) so.Attributes.Set( "MacroAlbedo", _macroTex );

		// World-locked scale (same for all chunks)
		var uvScale = new Vector2( 1f / worldSizeX, 1f / worldSizeY );
		so.Attributes.Set( "WorldToHM_UVScale", uvScale );
		so.Attributes.Set( "WorldToCTRL_UVScale", uvScale );
		so.Attributes.Set( "WorldToROAD_UVScale", uvScale );

		// Per-chunk world-space offset encoded as UV offset
		Vector2 chunkWorld = new Vector2( ch.GO.WorldPosition.x, ch.GO.WorldPosition.y );
		Vector2 uvOffset = new Vector2( chunkWorld.x / worldSizeX, chunkWorld.y / worldSizeY );
		so.Attributes.Set( "HM_UV_Offset", uvOffset );
		so.Attributes.Set( "CTRL_UV_Offset", uvOffset );
		so.Attributes.Set( "ROAD_UV_Offset", uvOffset );

		// Height scale (meters per [0..1] byte)
		float heightMetersScale = HeightMap != null ? (255f * HeightMap.MetersPerLevel) : 255f;
		so.Attributes.Set( "HeightMetersScale", heightMetersScale );

		// Optional tilings (can be overridden per material)
		so.Attributes.Set( "g_GrassTilingMeters", 10f );
		so.Attributes.Set( "g_RockTilingMeters", 10f );
		so.Attributes.Set( "g_DirtTilingMeters", 10f );

		// Macro controls (optional)
		so.Attributes.Set( "g_MacroTilingMeters", 128f );  // very coarse
		so.Attributes.Set( "g_MacroBlend", 0.25f );

		// Road defaults (align with shader)
		so.Attributes.Set( "g_RoadPriority", 0.7f );
		so.Attributes.Set( "g_RoadShoulderFade", 0.35f );
		

	}

	
	[Button( "Export Height PNG (normalized)" )]
	public void ExportHeightPngNormalized()
	{
		if ( HeightMap == null ) { Log.Warning( "No HeightMap" ); return; }

		int w = HeightMap.Width, h = HeightMap.Length;
		var src = HeightMap.HeightClass;
		if ( src == null || src.Length != w * h ) { Log.Warning( "Bad HeightClass buffer" ); return; }

		// Find min/max to stretch contrast to 0..255
		byte vmin = 255, vmax = 0;
		for ( int i = 0; i < src.Length; i++ ) { byte v = src[i]; if ( v < vmin ) vmin = v; if ( v > vmax ) vmax = v; }
		float scale = (vmax > vmin) ? (255f / (vmax - vmin)) : 1f;

		var rgba = new byte[w * h * 4];
		for ( int i = 0; i < src.Length; i++ )
		{
			byte v255 = (byte)Math.Clamp( (int)((src[i] - vmin) * scale + 0.5f), 0, 255 );
			int o = i * 4;
			rgba[o + 0] = v255; rgba[o + 1] = v255; rgba[o + 2] = v255; rgba[o + 3] = 255;
		}

		FileSystem.Data.CreateDirectory( "heightmaps" );
		using var tex = Texture.Create( w, h ).WithFormat( ImageFormat.RGBA8888 ).Finish();
		tex.Update( rgba );
		using var stream = FileSystem.Data.OpenWrite( "heightmaps/heightmap_full_norm.png", System.IO.FileMode.Create );
		stream.Write( tex.GetBitmap( 0 ).ToPng() );
		Log.Info( "Wrote heightmaps/heightmap_full_norm.png" );
	}



	// ===================== Misc helpers ======================
	private int GetChunkStamp( int cx, int cy )
	{
		int x0 = cx * ChunkSize, y0 = cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		uint h = 2166136261u, P = 16777619u;
		for ( int y = y0; y < y1; y += 4 )
			for ( int x = x0; x < x1; x += 4 )
			{
				uint v = HeightMap.GetHeightClass( x, y );
				h ^= v; h *= P; h ^= (uint)x; h *= P; h ^= (uint)y; h *= P;
			}
		h ^= (uint)LayerZ; h *= P;
		return unchecked((int)h);
	}

	private sealed class Chunk
	{
		public (int cx, int cy) Key;
		public GameObject GO;
		public ModelRenderer MR;
		public Model RenderModel;
		public int Stamp = int.MinValue;
		public bool Wanted = true;
	}

	private enum RampDir : byte { None, North, South, East, West }
}

[StructLayout( LayoutKind.Sequential )]
struct TerrainVertex
{
	public Vector3 Position;
	public Vector3 Normal;
	public Vector4 Tangent;
	public Vector2 TexCoord0;
	public Vector4 Color;
}

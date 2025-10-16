using Sandbox;
using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// FoliageBatcher (mesh-merge for s&box)
/// - Batches many instances of a single prototype Model into per-chunk merged models.
/// - Uses Model.GetVertices / GetIndices (experimental) to read prototype geometry.
/// - Transforms vertices per instance and appends them into a combined Mesh.
/// - Avoids Matrix4x4; uses Transform math (pos/rot/scale) directly.
///
/// How to use:
/// 1) Add this component to a GameObject.
/// 2) Assign Prototype (Model) and optionally PrototypeMaterial.
/// 3) Call AddInstance(pos, rot, scale) repeatedly (e.g., from your scatter step).
/// 4) It auto-rebuilds chunks on the client each frame when dirty.
///
/// Notes:
/// - This path avoids ModelBuilder.AddModel (which you said isn't available) and instead
///   builds a Mesh by duplicating the prototype's vertices/indices.
/// - If your prototype has multiple meshes (submeshes), all are baked.
/// - You can raise MaxVertsPerMesh if your target supports 32-bit indices universally.
/// </summary>
public sealed class FoliageBatcher : Component
{
	[Property] public Model Prototype { get; set; }
	[Property] public Material PrototypeMaterial { get; set; } // optional override; falls back to prototype's first material

	[Property, Group( "Batching" )] public int ChunkSize { get; set; } = 64;          // meters per chunk in XY
	[Property, Group( "Batching" )] public int MaxVertsPerMesh { get; set; } = 60000; // budget per merged mesh (safety under 65k)
	[Property, Group( "Culling" )] public bool DisableWhenOffscreen { get; set; } = true; // simple frustum toggle per part

	private readonly Dictionary<Int2, FoliageChunk> _chunks = new();
	private List<ProtoSubmesh> _proto; // cached geometry from Prototype

	/// <summary>Add a foliage instance to be batched.</summary>
	public void AddInstance( Vector3 position, Rotation rotation, Vector3 scale )
	{
		if ( Prototype == null )
		{
			Log.Warning( "[FoliageBatcher] Prototype is null. Ignoring AddInstance." );
			return;
		}

		// Lazy-cache the prototype geometry once.
		if ( _proto == null )
		{
			_proto = CachePrototype( Prototype );
			if ( _proto.Count == 0 )
			{
				Log.Warning( "[FoliageBatcher] Prototype has no readable meshes (GetVertices/GetIndices)." );
				return;
			}
		}

		var coord = new Int2( (int)MathF.Floor( position.x / ChunkSize ),
							 (int)MathF.Floor( position.y / ChunkSize ) );

		if ( !_chunks.TryGetValue( coord, out var chunk ) )
		{
			chunk = new FoliageChunk( this, coord );
			_chunks.Add( coord, chunk );
		}

		chunk.Add( position, rotation, scale );
	}

	
	protected override void OnFixedUpdate()
	{
		foreach ( var kv in _chunks )
			kv.Value.Tick();
	}

	// ---------------------- Prototype caching ----------------------

	private static List<ProtoSubmesh> CachePrototype( Model model )
	{
		var list = new List<ProtoSubmesh>();

		/*int mc = model.MeshCount;
		if ( mc <= 0 ) return list;

		// Fallback material if user didn't set one
		Material fallbackMat = model.Materials.FirstOrDefault();

		for ( int m = 0; m < mc; m++ )
		{
			// Experimental APIs (available per user dump):
			var srcVerts = model.GetVertices();      // Vertex[] (Sandbox.Vertex)
			var srcIndices = model.GetIndices();     // int[] or ushort[] -> we'll normalize to int[]

			if ( srcVerts == null || srcVerts.Length == 0 ) continue;
			if ( srcIndices == null || srcIndices.Length == 0 ) continue;

			var mat = fallbackMat; // per-submesh material resolution could be added here if needed

			// Normalize indices to int[]
			int[] idx;
			if ( srcIndices is uint[] ints ) idx = ints;
			else if ( srcIndices is int[] ush )
			{
				idx = new uint[ush.Length];
				for ( int i = 0; i < ush.Length; i++ ) idx[i] = ush[i];
			}
			else
			{
				// Last resort: copy via IEnumerable
				idx = srcIndices.Cast<uint>().ToArray();
			}

			list.Add( new ProtoSubmesh { Vertices = srcVerts, Indices = idx, Material = mat } );
		}*/

		return list;
	}



	private sealed class ProtoSubmesh
	{
		public Vertex[] Vertices; // local-space vertices
		public uint[] Indices;     // 0-based indices
		public Material Material;  // original or fallback
	}

	// ---------------------- Chunk ----------------------

	private sealed class FoliageChunk
	{
		private readonly FoliageBatcher _owner;
		private readonly Int2 _coord;

		private readonly List<(Vector3 pos, Rotation rot, Vector3 scale)> _pending = new();
		private readonly List<ModelRenderer> _parts = new(); // split by vertex budget
		private bool _dirty;

		private BBox _bounds;
		private bool _boundsInit;

		public FoliageChunk( FoliageBatcher owner, Int2 coord )
		{
			_owner = owner;
			_coord = coord;
		}

		public void Add( Vector3 pos, Rotation rot, Vector3 scale )
		{
			_pending.Add( (pos, rot, scale) );
			_dirty = true;

			if ( !_boundsInit )
			{
				_bounds = new BBox( pos, pos );
				_boundsInit = true;
			}
			else
			{
				_bounds = _bounds.AddPoint( pos );
			}
		}

		public void Tick()
		{
			

			if ( !_dirty ) return;
			_dirty = false;
			Rebuild();
		}

		private void Rebuild()
		{
			// destroy old parts
			foreach ( var r in _parts ) r.GameObject?.Destroy();
			_parts.Clear();

			if ( _pending.Count == 0 ) return;

			var protos = _owner._proto;
			int maxVerts = Math.Max( 1000, _owner.MaxVertsPerMesh );

			// Working buffers for a single part
			var vbuf = new List<Vertex>( 4096 );
			var ibuf = new List<int>( 8192 );

			void FlushPart()
			{
				if ( vbuf.Count == 0 || ibuf.Count == 0 )
				{
					vbuf.Clear();
					ibuf.Clear();
					return;
				}

				// Choose material: explicit override wins; fallback to prototype's first
				var mat = _owner.PrototypeMaterial ?? protos.FirstOrDefault()?.Material;
				if ( mat == null )
				{
					// We require *some* material to create a Mesh
					mat = Material.Load( "materials/dev/reflectivity_30.vmat" );
				}

				var mesh = new Mesh();
				mesh.Material = mat;

				// Build vertex buffer using the engine's Vertex layout
				mesh.CreateVertexBuffer<Vertex>( Sandbox.Vertex.Layout );
				mesh.SetVertexBufferSize( vbuf.Count );
				mesh.SetVertexBufferData( vbuf, 0 );

				// Build index buffer
				mesh.CreateIndexBuffer();
				mesh.SetIndexBufferSize( ibuf.Count );
				mesh.SetIndexBufferData(  ibuf, 0 );
				mesh.SetIndexRange( 0, ibuf.Count );

				var mb = new ModelBuilder();
				mb.AddMesh( mesh );
				var model = mb.Create();

				var go = new GameObject( true, $"FoliageChunk[{_coord.x},{_coord.y}]_part{_parts.Count}" );
				var renderer = go.Components.Create<ModelRenderer>();
				renderer.Model = model;
				if ( _owner.PrototypeMaterial != null )
					renderer.MaterialOverride = _owner.PrototypeMaterial;
				_parts.Add( renderer );

				vbuf.Clear();
				ibuf.Clear();
			}

			/*foreach ( var (pos, rot, scale) in _pending )
			{
				foreach ( var sm in protos )
				{
					uint baseVertex = (uint) vbuf.Count;

					// Append transformed vertices
					var srcv = sm.Vertices;
					for ( int i = 0; i < srcv.Length; i++ )
					{
						var v = srcv[i];
						var lp = Multiply( v.Position, scale );          // non-uniform scale in object space
						var wp = pos + rot * lp;                         // rotate + translate
						var wn = (rot * v.Normal).Normal;                // ignore scale for normals (good enough)
						v.Position = wp;
						v.Normal = wn;
						vbuf.Add( v );
					}

					// Append indices with offset
					var srci = sm.Indices;
					for ( int i = 0; i < srci.Length; i++ )
						ibuf.Add( baseVertex + srci[i] );

					// If we�re about to exceed the vertex budget, flush now
					if ( vbuf.Count >= maxVerts )
						FlushPart();
				}
			}*/

			FlushPart();
			_pending.Clear();
		}

		private static Vector3 Multiply( Vector3 a, Vector3 b ) => new( a.x * b.x, a.y * b.y, a.z * b.z );
	}

	// ---------------------- Helpers ----------------------

	private readonly struct Int2 : IEquatable<Int2>
	{
		public readonly int x, y;
		public Int2( int x, int y ) { this.x = x; this.y = y; }
		public bool Equals( Int2 other ) => x == other.x && y == other.y;
		public override bool Equals( object obj ) => obj is Int2 o && Equals( o );
		public override int GetHashCode() => HashCode.Combine( x, y );
	}
}

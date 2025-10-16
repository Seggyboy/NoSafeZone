using Sandbox;
using System;
using System.Collections.Generic;

public sealed class EdgeCornerPlacer : Component
{
	[Property] public Board Board { get; set; }
	[Property] public FogOfWar Fog { get; set; }                  // FoW source
	[Property] public HeightClassMap HeightMap { get; set; }

	[Property] public bool ShowWhenExplored { get; set; } = true; // show pieces when tiles are explored (grey)

	[Property] public Model RampModel { get; set; }     // Δ = 1 edge
	[Property] public Model CornerModel { get; set; }   // Δ = 1 along +X and +Y from a shared corner
	[Property] public int ChunkSize { get; set; } = 64;

	[Property, Range( 0.1f, 1f )] public float InsetFrac { get; set; } = 0.90f;
	[Property] public float RampThickness { get; set; } = 0.5f;

	[Property] public int BuildsPerFrame { get; set; } = 1;
	[Property] public int ViewPaddingTiles { get; set; } = 1;

	[Property] public float EdgeModelScale { get; set; } = 4.2f;  // uniform scale for all edge pieces
	[Property] public float EdgeZOffset { get; set; } = 0.02f;    // lift to avoid z-fighting
	[Property] public float EdgeFacingOffsetDeg { get; set; } = 0f;

	[Property] public float EdgeHeightScale { get; set; } = 1f;   // if visuals are lifted by (cls * metersPerLevel * lift), set to that lift
	[Property] public bool UseVisualHeight { get; set; } = false; // if HeightMap exposes GetHeightMeters(x,y)
	[Property] public bool CornerYawDiagonal { get; set; } = false;

	[Property] public int MaxPoolSize { get; set; } = 1500;   // hard cap for pooled GOs
	[Property] public int PoolTrimPerFrame { get; set; } = 256; // how many to destroy per frame when over cap


	private readonly Stack<GameObject> _globalPool = new();
	private GameObject _poolRoot;

	// Runtime view state
	public int ViewMinX { get; private set; } = -1;
	public int ViewMinY { get; private set; } = -1;
	public int ViewMaxX { get; private set; } = -2;
	public int ViewMaxY { get; private set; } = -2;
	public int ViewZ { get; private set; } = 0;

	private sealed class ChunkObj
	{
		public GameObject Parent;
		public List<GameObject> Children = new();
		public (int cx, int cy) Key;
		public bool Wanted;
		public int Stamp = -1;
		public int ActiveCount;
	}

	// Optional (not used, kept for future)
	[Flags]
	private enum VMask : byte
	{
		None = 0,
		XUp = 1 << 0,
		XDown = 1 << 1,
		YUp = 1 << 2,
		YDown = 1 << 3
	}

	// Reverse index: tileIdx -> edge/corner pieces affected by that tile
	private readonly Dictionary<int, List<EdgePiece>> _watchers = new();
	private readonly Dictionary<(int, int), ChunkObj> _chunks = new();

	protected override void OnEnabled()
	{
		Fog ??= Scene.GetAllComponents<FogOfWar>().FirstOrDefault();
		if ( Fog != null ) FogOfWar.OnTileVisibilityChanged += HandleTileVisChanged;

		_poolRoot ??= new GameObject( "edge_pool_root" );
		_poolRoot.SetParent( GameObject );
		_poolRoot.Enabled = false; // keep hidden
	}

	// Create or reuse a pooled piece, parent it to target parent
	private GameObject RentPiece( GameObject parent )
	{
		GameObject go = _globalPool.Count > 0 ? _globalPool.Pop() : CreateFreshPiece();
		go.SetParent( parent );
		go.Enabled = true;
		return go;
	}

	private void ReturnPiece( GameObject go )
	{
		if ( go == null || !go.IsValid ) return;

		// Unregister any watcher links
		var ep = go.GetComponent<EdgePiece>();
		if ( ep != null && ep.ControlIdx != null )
		{
			foreach ( var idx in ep.ControlIdx )
				if ( _watchers.TryGetValue( idx, out var list ) ) list.Remove( ep );
			ep.ControlIdx = null;
		}

		go.Enabled = false;
		go.SetParent( _poolRoot );
		_globalPool.Push( go );
	}

	private void TrimGlobalPool()
	{
		// Destroy overflow gradually to avoid spikes
		int overflow = _globalPool.Count - MaxPoolSize;
		if ( overflow <= 0 ) return;

		int toDestroy = Math.Min( overflow, PoolTrimPerFrame );
		for ( int i = 0; i < toDestroy; i++ )
		{
			var go = _globalPool.Pop();
			if ( go != null && go.IsValid ) go.Destroy();
		}
	}

	private GameObject CreateFreshPiece()
	{
		var go = new GameObject( "edge_piece_pooled" );
		go.AddComponent<ModelRenderer>();
		go.AddComponent<EdgePiece>();
		return go;
	}


	protected override void OnDisabled()
	{
		FogOfWar.OnTileVisibilityChanged -= HandleTileVisChanged;
		_watchers.Clear();
	}

	// Public API ------------------------------------------------------------
	public void SetViewBounds( int minX, int minY, int maxX, int maxY, int z, bool force = false )
	{
		if ( Board == null || HeightMap == null ) return;

		minX = Math.Max( 0, minX - ViewPaddingTiles );
		minY = Math.Max( 0, minY - ViewPaddingTiles );
		maxX = Math.Min( Board.Width - 1, maxX + ViewPaddingTiles );
		maxY = Math.Min( Board.Length - 1, maxY + ViewPaddingTiles );

		bool same = !force &&
					minX == ViewMinX && minY == ViewMinY &&
					maxX == ViewMaxX && maxY == ViewMaxY && z == ViewZ;
		if ( same ) return;

		ViewMinX = minX; ViewMinY = minY; ViewMaxX = maxX; ViewMaxY = maxY; ViewZ = z;

		int cs = Math.Max( 1, ChunkSize );
		int cminX = minX / cs, cminY = minY / cs;
		int cmaxX = maxX / cs, cmaxY = maxY / cs;

		foreach ( var ch in _chunks.Values ) ch.Wanted = false;

		for ( int cy = cminY; cy <= cmaxY; cy++ )
			for ( int cx = cminX; cx <= cmaxX; cx++ )
			{
				var key = (cx, cy);
				if ( !_chunks.TryGetValue( key, out var ch ) )
				{
					ch = new ChunkObj { Key = key };
					_chunks[key] = ch;
				}
				ch.Wanted = true;
			}
	}

	protected override void OnUpdate()
	{
		if ( Board == null || HeightMap == null ) return;

		int built = 0;

		// Build/refresh some wanted chunks per frame
		foreach ( var kv in _chunks )
		{
			if ( built >= BuildsPerFrame ) break;
			var ch = kv.Value;
			if ( !ch.Wanted ) continue;

			HeightMap.EnsureChunk( ch.Key.cx, ch.Key.cy );

			int stamp = GetChunkStamp( ch.Key.cx, ch.Key.cy );
			bool needBuild = ch.Parent == null || !ch.Parent.IsValid || ch.Stamp != stamp;

			if ( needBuild )
			{
				BuildChunk( ch );
				ch.Stamp = stamp;
				built++;
			}

			if ( ch.Parent != null && ch.Parent.IsValid )
				ch.Parent.Enabled = true;
		}

		// Hide or recycle out-of-view chunks
		foreach ( var kv in _chunks )
		{
			var ch = kv.Value;
			if ( ch.Wanted )
			{
				if ( ch.Parent != null && ch.Parent.IsValid ) ch.Parent.Enabled = true;
				continue;
			}

			// Optional: recycle children instead of just disabling parent
			if ( ch.Children.Count > 0 )
			{
				for ( int i = ch.Children.Count - 1; i >= 0; i-- )
				{
					var go = ch.Children[i];
					ch.Children.RemoveAt( i );
					ReturnPiece( go );
				}
				ch.ActiveCount = 0;
			}

			if ( ch.Parent != null && ch.Parent.IsValid ) ch.Parent.Enabled = false;
		}

		TrimGlobalPool();
	}

	protected override void OnDestroy()
	{
		foreach ( var ch in _chunks.Values )
		{
			UnregisterAll( ch );
			if ( ch.Parent != null && ch.Parent.IsValid ) ch.Parent.Destroy();
		}
		_chunks.Clear();
		_watchers.Clear();
	}

	// Building one chunk ----------------------------------------------------
	private struct PieceReq
	{
		public Model Model;
		public Transform Tr;
		public int[] Control; // tile indices that control visibility
	}

	private void BuildChunk( ChunkObj ch )
	{
		float ts = GameConstants.Map.TILESIZE;
		float m = HeightMap.MetersPerLevel;
		float zLayer = ViewZ * GameConstants.Map.LAYERHEIGHT;

		if ( ch.Parent == null || !ch.Parent.IsValid )
		{
			ch.Parent = new GameObject( $"edge_chunk_{ch.Key.cx}_{ch.Key.cy}" );
			ch.Parent.SetParent( GameObject );
		}

		// cleanup old watchers before rebuild
		UnregisterAll( ch );

		var required = ListPool<PieceReq>.Rent();

		int x0 = ch.Key.cx * ChunkSize;
		int y0 = ch.Key.cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		// ---------- PASS A: RAMPS on edges where |Δ| == 1 ----------
		for ( int y = y0; y < y1; y++ )
			for ( int x = x0; x < x1; x++ )
			{
				byte hC = HeightMap.GetHeightClass( x, y );

				// +X edge
				if ( x + 1 < Board.Width )
				{
					byte hE = HeightMap.GetHeightClass( x + 1, y );
					int d = hE - hC;
					if ( d == 1 || d == -1 )
					{
						var tr = RampXTransform( x, y, d > 0, ts, m, zLayer );
						var control = new[] { Board.Index( x, y, ViewZ ), Board.Index( x + 1, y, ViewZ ) };
						required.Add( new PieceReq { Model = RampModel, Tr = tr, Control = control } );
					}
				}

				// +Y edge
				if ( y + 1 < Board.Length )
				{
					byte hS = HeightMap.GetHeightClass( x, y + 1 );
					int d = hS - hC;
					if ( d == 1 || d == -1 )
					{
						var tr = RampYTransform( x, y, d > 0, ts, m, zLayer );
						var control = new[] { Board.Index( x, y, ViewZ ), Board.Index( x, y + 1, ViewZ ) };
						required.Add( new PieceReq { Model = RampModel, Tr = tr, Control = control } );
					}
				}
			}

		// ---------- PASS B: CORNERS at vertices ----------
		int vx0 = Math.Max( x0, 1 ), vy0 = Math.Max( y0, 1 );
		int vx1 = Math.Min( x1, Board.Width );   // exclusive
		int vy1 = Math.Min( y1, Board.Length );  // exclusive

		for ( int vy = vy0; vy < vy1; vy++ )
			for ( int vx = vx0; vx < vx1; vx++ )
			{
				int hSW = HeightMap.GetHeightClass( vx - 1, vy - 1 );
				int hSE = HeightMap.GetHeightClass( vx, vy - 1 );
				int hNW = HeightMap.GetHeightClass( vx - 1, vy );
				int hNE = HeightMap.GetHeightClass( vx, vy );

				int dxS = hSE - hSW;   // along +X on south row
				int dxN = hNE - hNW;   // along +X on north row
				int dyW = hNW - hSW;   // along +Y on west col
				int dyE = hNE - hSE;   // along +Y on east col

				void TryQuad( Quad q, int a, int b )
				{
					int sa = OrientedSign( a );
					int sb = OrientedSign( b );
					if ( sa == 0 || sb == 0 ) return;

					Quad placeQ = (sa < 0 && sb < 0) ? Opposite( q ) : q;

					var (tx, ty) = QuadTile( vx, vy, placeQ );
					if ( tx < x0 || ty < y0 || tx >= x1 || ty >= y1 ) return;

					float yaw = YawToVertex( placeQ );
					var tr = CornerOnTile( tx, ty, yaw, ts, m, zLayer );

					var control = ControlAtVertex( vx, vy );
					required.Add( new PieceReq { Model = CornerModel, Tr = tr, Control = control } );
				}

				// SW uses +X(south), +Y(west)
				TryQuad( Quad.SW, dxS, dyW );
				// SE uses -X(south), +Y(east)
				TryQuad( Quad.SE, -dxS, dyE );
				// NW uses +X(north), -Y(west)
				TryQuad( Quad.NW, dxN, -dyW );
				// NE uses -X(north), -Y(east)
				TryQuad( Quad.NE, -dxN, -dyE );
			}

		// ---------- assign to pooled children ----------
		int needed = required.Count;
		EnsureChildCount( ch, needed );

		for ( int i = 0; i < needed; i++ )
		{
			var req = required[i];
			var child = ch.Children[i];

			child.Enabled = true;
			if ( child.Parent != ch.Parent ) child.SetParent( ch.Parent );

			var mr = child.GetComponent<ModelRenderer>();
			mr.Model = req.Model;

			child.WorldPosition = req.Tr.Position;
			child.WorldRotation = req.Tr.Rotation;
			//child.WorldScale = new Vector3( EdgeModelScale );

			var ep = child.GetComponent<EdgePiece>();
			ep.Setup( Fog, ShowWhenExplored, req.Control );
			RegisterWatcher( ep );
		}

		ch.ActiveCount = needed;
		ListPool<PieceReq>.Return( required );
	}


	private void FreeChildren()
	{
		foreach ( var kv in _chunks )
		{
			var ch = kv.Value;
			if ( ch.Wanted )
			{
				if ( ch.Parent != null && ch.Parent.IsValid ) ch.Parent.Enabled = true;
				continue;
			}

			// Optional: recycle children instead of just disabling parent
			if ( ch.Children.Count > 0 )
			{
				for ( int i = ch.Children.Count - 1; i >= 0; i-- )
				{
					var go = ch.Children[i];
					ch.Children.RemoveAt( i );
					ReturnPiece( go );
				}
				ch.ActiveCount = 0;
			}

			if ( ch.Parent != null && ch.Parent.IsValid ) ch.Parent.Enabled = false;
		}
	}

	private void EnsureChildCount( ChunkObj ch, int needed )
	{
		// Rent until we have enough
		while ( ch.Children.Count < needed )
		{
			var go = RentPiece( ch.Parent );
			ch.Children.Add( go );
		}

		// Return excess
		for ( int i = ch.Children.Count - 1; i >= needed; i-- )
		{
			var go = ch.Children[i];
			ch.Children.RemoveAt( i );
			ReturnPiece( go );
		}
	}

	// Visibility wiring -----------------------------------------------------
	private void RegisterWatcher( EdgePiece p )
	{
		if ( p == null || p.ControlIdx == null ) return;
		foreach ( var idx in p.ControlIdx )
		{
			if ( !_watchers.TryGetValue( idx, out var list ) )
				_watchers[idx] = list = new List<EdgePiece>( 2 );
			list.Add( p );
		}
	}

	private void UnregisterAll( ChunkObj ch )
	{
		if ( ch?.Children == null ) return;
		foreach ( var go in ch.Children )
		{
			var ep = go?.GetComponent<EdgePiece>();
			if ( ep == null || ep.ControlIdx == null ) continue;
			foreach ( var idx in ep.ControlIdx )
				if ( _watchers.TryGetValue( idx, out var list ) ) list.Remove( ep );
			ep.ControlIdx = null;
		}
	}


	private void HandleTileVisChanged( int idx, VisibilityState _ )
	{
		if ( _watchers.TryGetValue( idx, out var list ) )
		{
			for ( int i = 0; i < list.Count; i++ )
				list[i]?.Refresh();
		}
	}

	// Helpers ---------------------------------------------------------------
	private int[] ControlAtVertex( int vx, int vy )
	{
		static bool InB( Board b, int xx, int yy ) => (uint)xx < (uint)b.Width && (uint)yy < (uint)b.Length;

		Span<int> tmp = stackalloc int[4];
		int n = 0;
		if ( InB( Board, vx - 1, vy - 1 ) ) tmp[n++] = Board.Index( vx - 1, vy - 1, ViewZ );
		if ( InB( Board, vx, vy - 1 ) ) tmp[n++] = Board.Index( vx, vy - 1, ViewZ );
		if ( InB( Board, vx - 1, vy ) ) tmp[n++] = Board.Index( vx - 1, vy, ViewZ );
		if ( InB( Board, vx, vy ) ) tmp[n++] = Board.Index( vx, vy, ViewZ );

		var arr = new int[n];
		for ( int i = 0; i < n; i++ ) arr[i] = tmp[i];
		return arr;
	}

	// === Transform builders ===
	[Property] public bool OriginAtTileCenter { get; set; } = true;
	[Property, Range( 0.25f, 1f )] public float EdgeSpanFrac { get; set; } = 0.5f;

	private float SampleBaseMeters( int x, int y, float metersPerLevel )
	{
		if ( UseVisualHeight && HeightMap is not null )
			return HeightMap.GetHeightMeters( x, y );

		byte cls = HeightMap.GetHeightClass( x, y );
		return cls * metersPerLevel * EdgeHeightScale;
	}

	private Transform EdgeTransformAtLowerTile( int lx, int ly, float baseMeters, float ts, float zLayer, float yawDeg )
	{
		var pos = new Vector3(
			(lx + 0.5f) * ts,
			(ly + 0.5f) * ts,
			zLayer + baseMeters + EdgeZOffset
		);

		return new Transform(
			pos,
			Rotation.FromYaw( yawDeg + EdgeFacingOffsetDeg ),
			new Vector3( EdgeModelScale )
		);
	}

	[Property] public int CornerFacingOffsetDeg { get; set; } = 270;

	// (x,y) ↔ (x+1,y)
	private Transform RampXTransform( int x, int y, bool _ignored, float ts, float m, float zLayer )
	{
		byte hl = HeightMap.GetHeightClass( x, y );
		byte hr = HeightMap.GetHeightClass( x + 1, y );
		bool leftIsLower = hl <= hr;

		int lx = leftIsLower ? x : x + 1;
		int ly = y;

		float baseMeters = SampleBaseMeters( lx, ly, m );

		float yaw = leftIsLower ? 0f : 180f; // face toward the other tile along X
		return EdgeTransformAtLowerTile( lx, ly, baseMeters, ts, zLayer, yaw );
	}

	// (x,y) ↔ (x,y+1)
	private Transform RampYTransform( int x, int y, bool _ignored, float ts, float m, float zLayer )
	{
		byte hd = HeightMap.GetHeightClass( x, y );
		byte hu = HeightMap.GetHeightClass( x, y + 1 );
		bool downIsLower = hd <= hu;

		int lx = x;
		int ly = downIsLower ? y : y + 1;

		float baseMeters = SampleBaseMeters( lx, ly, m );

		float yaw = downIsLower ? 90f : 270f; // face toward the other tile along Y
		return EdgeTransformAtLowerTile( lx, ly, baseMeters, ts, zLayer, yaw );
	}

	// Corner at (+X,+Y) of cell (x,y)
	private Transform CornerTransform( int x, int y, bool low, float ts, float m, float zLayer )
	{
		int tx = low ? x : (x + 1);
		int ty = low ? y : (y + 1);

		float baseMeters = SampleBaseMeters( tx, ty, m );
		float yaw = low ? 45f : 225f;

		return EdgeTransformAtLowerTile( tx, ty, baseMeters, ts, zLayer, yaw );
	}

	private enum Quad { SW, SE, NW, NE }

	private (int tx, int ty) QuadTile( int vx, int vy, Quad q ) => q switch
	{
		Quad.SW => (vx - 1, vy - 1),
		Quad.SE => (vx, vy - 1),
		Quad.NW => (vx - 1, vy),
		_ => (vx, vy),   // NE
	};

	private Quad Opposite( Quad q ) => q switch
	{
		Quad.SW => Quad.NE,
		Quad.SE => Quad.NW,
		Quad.NW => Quad.SE,
		_ => Quad.SW,
	};

	[Property] public float CornerBaseYaw { get; set; } = 90f;

	private float YawToVertex( Quad q ) => NormalizeDeg( CornerBaseYaw + 90f * QuadStep( q ) );
	private static int QuadStep( Quad q ) => q switch { Quad.SW => 0, Quad.SE => 1, Quad.NE => 2, Quad.NW => 3, _ => 0 };
	private static int OrientedSign( int v ) => (v > 0) ? 1 : (v < 0 ? -1 : 0);

	private Transform CornerOnTile( int tx, int ty, float yawDeg, float ts, float metersPerLevel, float zLayer )
	{
		float baseM = SampleBaseMeters( tx, ty, metersPerLevel );
		var pos = new Vector3( (tx + 0.5f) * ts, (ty + 0.5f) * ts, zLayer + baseM + EdgeZOffset );
		return new Transform( pos, Rotation.FromYaw( yawDeg + EdgeFacingOffsetDeg ), new Vector3( 1, 1, 1 ) );
	}

	private static float NormalizeDeg( float d )
	{
		d %= 360f;
		if ( d < 0f ) d += 360f;
		return d;
	}

	// Chunk stamp / dirtiness -----------------------------------------------
	private int GetChunkStamp( int cx, int cy )
	{
		int x0 = cx * ChunkSize;
		int y0 = cy * ChunkSize;
		int x1 = Math.Min( x0 + ChunkSize, Board.Width );
		int y1 = Math.Min( y0 + ChunkSize, Board.Length );

		int h = 146959810; // FNV-ish
		for ( int y = y0; y < y1; y += 8 )
			for ( int x = x0; x < x1; x += 8 )
				h = (h ^ HeightMap.GetHeightClass( x, y )) * 16777619;
		return h;
	}

	// Tiny pooled list util -------------------------------------------------
	private static class ListPool<T>
	{
		private static readonly Stack<List<T>> pool = new();
		public static List<T> Rent() => pool.Count > 0 ? pool.Pop() : new List<T>();
		public static void Return( List<T> list ) { list.Clear(); pool.Push( list ); }
	}
}

// Small component each piece uses to follow FoW visibility
public sealed class EdgePiece : Component
{
	[Property] public ModelRenderer Renderer { get; set; }
	public FogOfWar Fog;
	public int[] ControlIdx;    // tiles that control this piece
	public bool ShowWhenExplored;

	public void Setup( FogOfWar fog, bool showWhenExplored, int[] control )
	{
		Fog = fog;
		ShowWhenExplored = showWhenExplored;
		ControlIdx = control;
		Renderer ??= GameObject.GetComponent<ModelRenderer>();
		Refresh();
	}

	public void Refresh()
	{
		if ( Fog == null || Renderer == null || ControlIdx == null ) return;

		bool anyNow = false, anyEver = false;
		foreach ( var idx in ControlIdx )
		{
			if ( idx < 0 || idx >= Fog.TileState.Length ) continue;
			var s = Fog.TileState[idx];
			if ( s == VisibilityState.Visible ) anyNow = true;
			if ( s != VisibilityState.UnExplored ) anyEver = true; // Visible or Explored
		}

		bool show = anyNow || (ShowWhenExplored && anyEver);

		//Renderer.Enabled = show; // ← critical
		Renderer.Tint = anyNow ? Color.White : (show ? Color.Gray : Color.Gray);
	}


}

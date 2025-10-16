using System;

public sealed class RoadOverlayManager
{
	readonly Dictionary<(int cx, int cz), OverlayChunkPainter> _painters = new();

	readonly int tilesPerChunk;
	readonly float tileSize;
	readonly float chunkMeters;
	readonly int texSize;          // e.g., 1024
	readonly float metersPerTexel;   // = chunkMeters / texSize
	readonly float sdfRangeMeters;   // = 4f (match shader)

	public RoadOverlayManager( int tilesPerChunk, float tileSize, int texSize = 1024, float sdfRangeMeters = 4f )
	{
		this.tilesPerChunk = tilesPerChunk;
		this.tileSize = tileSize;
		this.chunkMeters = tilesPerChunk * tileSize;
		this.texSize = texSize;
		this.metersPerTexel = chunkMeters / texSize;
		this.sdfRangeMeters = sdfRangeMeters;
	}

	(int cx, int cz) ChunkIndexFromWorld( Vector2 p /* XZ */)
	{
		int cx = (int)MathF.Floor( p.x / chunkMeters );
		int cz = (int)MathF.Floor( p.y / chunkMeters );
		return (cx, cz);
	}

	OverlayChunkPainter GetOrCreatePainter( int cx, int cz )
	{
		if ( _painters.TryGetValue( (cx, cz), out var p ) ) return p;
		var origin = new Vector2( cx * chunkMeters, cz * chunkMeters );
		p = new OverlayChunkPainter( texSize, texSize, metersPerTexel, origin, rangeMeters: sdfRangeMeters );
		_painters[(cx, cz)] = p;
		return p;
	}

	/// Stamp one segment into all chunks it overlaps (inflated by road half-width + SDF range).
	public void StampRoadSegment( Segment2 s, float halfWidthMeters )
	{
		// Inflate segment AABB by painter’s SDF range + road half width
		float pad = halfWidthMeters + sdfRangeMeters;
		float minX = MathF.Min( s.A.x, s.B.x ) - pad;
		float maxX = MathF.Max( s.A.x, s.B.x ) + pad;
		float minY = MathF.Min( s.A.y, s.B.y ) - pad;
		float maxY = MathF.Max( s.A.y, s.B.y ) + pad;

		int cx0 = (int)MathF.Floor( minX / chunkMeters );
		int cx1 = (int)MathF.Floor( maxX / chunkMeters );
		int cz0 = (int)MathF.Floor( minY / chunkMeters );
		int cz1 = (int)MathF.Floor( maxY / chunkMeters );

		// For each overlapped chunk, stamp the 2-point “polyline” (capsule)
		var twoPoints = new List<Vector2>( 2 ) { s.A, s.B };
		for ( int cz = cz0; cz <= cz1; cz++ )
			for ( int cx = cx0; cx <= cx1; cx++ )
			{
				var painter = GetOrCreatePainter( cx, cz );
				painter.AddPolyline( twoPoints, halfWidthMeters, OverlayChannel.Road );
			}
	}

	/// Convenience: stamp many segments
	public void StampRoadSegments( IEnumerable<Segment2> segments, float halfWidthMeters )
	{
		foreach ( var s in segments ) StampRoadSegment( s, halfWidthMeters );
	}

	/// Call once per chunk after stamping to push to the shader.
	/// You’ll supply the material that the chunk renderer uses.
	public void UploadAllToMaterials( Func<int, int, Material> getMaterialForChunk, string textureParamName = "OverlayA" )
	{
		foreach ( var kv in _painters )
		{
			var (cx, cz) = kv.Key;
			var mat = getMaterialForChunk?.Invoke( cx, cz );	
			if ( mat == null ) continue;
			kv.Value.UploadToMaterial( mat, textureParamName );
		}
	}

	/// Optional: expose painter per chunk if you need to draw trails/paths later
	public OverlayChunkPainter GetPainter( int cx, int cz ) => _painters.TryGetValue( (cx, cz), out var p ) ? p : null;
}
public struct Segment2
{
	public Vector2 A, B; // world XZ in meters
	public Segment2( Vector2 a, Vector2 b ) { A = a; B = b; }
}

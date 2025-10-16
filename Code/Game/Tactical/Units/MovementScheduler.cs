using Sandbox;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

public sealed class MovementScheduler : Component, IMovementScheduler
{
	[Property] public float DefaultSpeed = 350f;
	[Property] public float FoWInterval = 0.08f;
	[Property] public float FootstepInterval = 0.22f;

	// --- Height sources (legacy kept; trace preferred) ---
	[Property] public HeightClassMap HeightMap { get; set; }   // optional fallback
	[Property] public bool UseVisualHeight { get; set; } = false;
	[Property] public float HeightScale { get; set; } = 1f;
	[Property] public bool Use3DSegmentLength { get; set; } = false;

	// --- Trace controls ---
	[Property] public bool UseTraceZ { get; set; } = true;      // NEW: master toggle
	[Property] public float TraceUp = 2048f;                    // start above
	[Property] public float TraceDown = 4096f;                  // cast below
	[Property] public float StandOff = 0f;                      // lift above ground to avoid z-fighting
	[Property] public string[] IgnoreTags = new[] { "character", "unit", "player" };

	private readonly List<MoveJob> _jobs = new( 64 );
	private readonly Dictionary<Character, int> _jobByUnit = new();

	// ========== Public API ==========
	public IMoveTicket Enqueue( Character c, List<int> path, float? speedOverride = null )
	{
		if ( c == null || c.Board == null || path == null || path.Count < 2 ) return CompletedTicket(); // return an already-done ticket

		// Cancel any existing job for this unit
		Cancel( c );

		// Ensure path starts at current tile
		if ( c.CurrentIndex != path[0] )
		{
			var repaired = new List<int>( path.Count + 1 );
			repaired.Add( c.CurrentIndex );
			repaired.AddRange( path );
			path = repaired;
		}

		// Copy to immutable array
		var idx = new int[path.Count];
		path.CopyTo( idx );

		// Build world polyline using TRACE Z (fallbacks to height/flat as needed)
		var pts = _vecPool.RentExact( idx.Length );
		for ( int i = 0; i < idx.Length; i++ )
			pts[i] = WorldCenterWithTraceZ( c, idx[i] );

		// Start from actual world position
		pts[0] = c.GameObject.WorldPosition;

		// Build segment lengths
		int segCount = Math.Max( 0, idx.Length - 1 );
		var segLen = _floatPool.RentExact( segCount );
		float total = 0f;
		for ( int i = 0; i < segCount; i++ )
		{
			Vector3 delta = pts[i + 1] - pts[i];
			if ( !Use3DSegmentLength ) delta = delta.WithZ( 0f );
			float len = delta.Length;
			segLen[i] = len;
			total += len;
		}

		if ( total <= 0.0001f )
		{
			_vecPool.Return( pts ); _floatPool.Return( segLen );
			return CompletedTicket();
		}

		var ticket = new MoveTicket();

		var job = new MoveJob
		{
			Unit = c,
			PathIdx = idx,
			WorldPts = pts,
			PtCount = idx.Length,
			SegLen = segLen,
			SegCount = segCount,
			Speed = speedOverride ?? DefaultSpeed,
			Seg = 0,
			OnSeg = 0f,
			PrevIdx = c.CurrentIndex,
			NextFoWAt = Time.Now,
			NextFootstepAt = Time.Now,
			Ticket = ticket
		};

		int slot = _jobs.Count;
		_jobs.Add( job );
		_jobByUnit[c] = slot;

		c.IsMoving = true;
		c.ModelRenderer?.Set( "walk", true );

		return ticket;
	}

	// helper: make a completed ticket for early-return cases
	private static IMoveTicket CompletedTicket()
	{
		var t = new MoveTicket();
		t.Complete();
		return t;
	}

	private sealed class MoveTicket : IMoveTicket
	{
		public bool IsDone { get; internal set; }
		public bool WasCanceled { get; internal set; }

		public event Action? Completed;
		private readonly TaskCompletionSource _tcs = new();

		public void Cancel()
		{
			WasCanceled = true;
			IsDone = true;
			_tcs.TrySetResult();
			Completed?.Invoke();
		}

		public Task WhenCompleted => _tcs.Task;

		internal void Complete()
		{
			IsDone = true;
			_tcs.TrySetResult();
			Completed?.Invoke();
		}
	}

	public void Cancel( Character c )
	{
		if ( c == null ) return;
		if ( !_jobByUnit.TryGetValue( c, out int idx ) ) return;
		CleanupJobAt( idx, stopUnit: false, canceled: true );
		c.MaybeRefreshVis();
	}

	private void CleanupJobAt( int idx, bool stopUnit, bool canceled )
	{
		var j = _jobs[idx];

		// complete/cancel the ticket
		if ( j.Ticket != null )
		{
			if ( canceled ) j.Ticket.Cancel();
			else j.Ticket.Complete();
		}

		_vecPool.Return( j.WorldPts );
		_floatPool.Return( j.SegLen );

		int last = _jobs.Count - 1;
		if ( idx != last )
		{
			var moved = _jobs[last];
			_jobs[idx] = moved;
			_jobByUnit[moved.Unit] = idx;
		}
		_jobs.RemoveAt( last );
		_jobByUnit.Remove( j.Unit );

		if ( stopUnit && j.Unit != null && j.Unit.IsValid() )
			StopUnit( j.Unit );
	}

	// ========== Main loop ==========
	protected override void OnUpdate()
	{
		if ( _jobs.Count == 0 ) return;

		float dt = Time.Delta;

		for ( int i = _jobs.Count - 1; i >= 0; i-- )
		{
			var j = _jobs[i];
			var u = j.Unit;

			if ( u == null || !u.IsValid() || u.Health <= 0 )
			{
				CleanupJobAt( i, stopUnit: false, true );
				continue;
			}

			// Pre-start TU gate
			if ( u.TimeUnits < u.CostPerTile && j.Seg == 0 && j.OnSeg <= 0f )
			{
				CleanupJobAt( i, stopUnit: true, true );
				continue;
			}

			float stepDist = j.Speed * dt;

			// Skip degenerate segments before moving
			while ( j.Seg < j.SegCount && j.SegLen[j.Seg] <= 0.00001f )
			{
				j.Seg++;
				j.OnSeg = 0f;
			}

			while ( stepDist > 0f && j.Seg < j.SegCount )
			{
				float segLength = j.SegLen[j.Seg];
				if ( segLength <= 0.00001f )
				{
					j.Seg++;
					j.OnSeg = 0f;
					continue;
				}

				float remain = segLength - j.OnSeg;
				float use = MathF.Min( remain, stepDist );
				j.OnSeg += use;
				stepDist -= use;

				float t = segLength > 0f ? j.OnSeg / segLength : 1f;
				Vector3 a = j.WorldPts[j.Seg];
				Vector3 b = j.WorldPts[j.Seg + 1];

				// Interpolate
				Vector3 p = Vector3.Lerp( a, b, t );

				// OPTIONAL: continuous ground hugging (expensive). Uncomment to retrace mid-segment.
				// if ( UseTraceZ ) p = p.WithZ( TraceZAtXY( u, p.WithZ(0f), a.z ) );

				u.GameObject.WorldPosition = p;

				// Face at segment boundaries / first step on segment
				if ( t >= 0.999f || j.OnSeg <= use + 0.0001f )
				{
					Vector3 dir = (b - a).WithZ( 0f ).Normal;
					if ( dir.Length > 0.0001f )
						u.GameObject.WorldRotation = Rotation.LookAt( dir, Vector3.Up );
					u.Forward = u.GameObject.WorldRotation.Forward.WithZ( 0f ).Normal;
				}

				// Finished this segment?
				if ( j.OnSeg >= segLength - 0.0001f )
				{
					// Guard: require next waypoint to exist
					if ( j.Seg + 1 >= j.PtCount )
					{
						u.GameObject.WorldPosition = j.WorldPts[j.PtCount - 1];
						u.Forward = u.GameObject.WorldRotation.Forward.WithZ( 0f ).Normal;
						CleanupJobAt( i, stopUnit: true, true );
						goto nextJob;
					}

					int nextIndex = j.PathIdx[j.Seg + 1];

					// TU gate BEFORE entering next cell
					if ( u.TimeUnits < u.CostPerTile )
					{
						u.GameObject.WorldPosition = j.WorldPts[j.Seg]; // stay at segment start
						CleanupJobAt( i, stopUnit: true, true );
						goto nextJob;
					}

					// Occupancy: claim next BEFORE releasing previous
					if ( u.IsBlockedByOther( nextIndex ) || !u.TryClaim( nextIndex ) )
					{
						u.GameObject.WorldPosition = j.WorldPts[j.Seg];
						CleanupJobAt( i, stopUnit: true, true );
						goto nextJob;
					}

					// Spend TU, advance ownership
					u.DeductTUs( u.CostPerTile );
					if ( j.PrevIdx >= 0 ) u.Release( j.PrevIdx );
					u.CurrentIndex = nextIndex;
					j.PrevIdx = nextIndex;

					// Footstep (throttled)
					if ( Time.Now >= j.NextFootstepAt )
					{
						u.AudioMap?.EmitAt( AudioMap.SoundClass.Footstep, u.GameObject.WorldPosition );
						j.NextFootstepAt = Time.Now + FootstepInterval;
					}

					// Advance to next segment
					j.Seg++;
					j.OnSeg = 0f;

					// Skip zero-length segments we just advanced into
					while ( j.Seg < j.SegCount && j.SegLen[j.Seg] <= 0.00001f )
						j.Seg++;

					// Snap to start of next segment (already baked with Z)
					if ( j.Seg < j.SegCount )
						u.GameObject.WorldPosition = j.WorldPts[j.Seg];

					// Throttled FoW
					if ( Time.Now >= j.NextFoWAt )
					{
						u.Forward = u.GameObject.WorldRotation.Forward.WithZ( 0f ).Normal;
						u.MaybeRefreshVis();
						j.NextFoWAt = Time.Now + FoWInterval;
					}
				}
			}

			// Finished whole path?
			if ( j.Seg >= j.SegCount )
			{
				u.GameObject.WorldPosition = j.WorldPts[j.PtCount - 1];
				u.Forward = u.GameObject.WorldRotation.Forward.WithZ( 0f ).Normal;
				u.MaybeRefreshVis();
				CleanupJobAt( i, stopUnit: true, true );
				continue;
			}

			_jobs[i] = j; // write back mutated struct
			nextJob:;
		}
	}

	// ========== internals ==========
	private void StopUnit( Character u )
	{
		u.ModelRenderer?.Set( "walk", false );
		u.IsMoving = false;
	}

	

	// ===== Job & exact-size pools =====
	private struct MoveJob
	{
		public Character Unit;
		public int[] PathIdx;
		public Vector3[] WorldPts;
		public int PtCount;
		public float[] SegLen;
		public int SegCount;
		public float Speed;
		public int Seg;
		public float OnSeg;
		public int PrevIdx;
		public float NextFoWAt;
		public float NextFootstepAt;
		public MoveTicket Ticket;
	}

	private static readonly ArrayPoolVec3 _vecPool = new();
	private static readonly ArrayPoolFloat _floatPool = new();

	private sealed class ArrayPoolVec3
	{
		private readonly Stack<Vector3[]> _pool = new();
		public Vector3[] RentExact( int count )
		{
			if ( _pool.Count > 0 )
			{
				var a = _pool.Pop();
				if ( a.Length == count ) return a;
			}
			return new Vector3[count];
		}
		public void Return( Vector3[] a ) { if ( a != null ) _pool.Push( a ); }
	}
	private sealed class ArrayPoolFloat
	{
		private readonly Stack<float[]> _pool = new();
		public float[] RentExact( int count )
		{
			if ( _pool.Count > 0 )
			{
				var a = _pool.Pop();
				if ( a.Length == count ) return a;
			}
			return new float[count];
		}
		public void Return( float[] a ) { if ( a != null ) _pool.Push( a ); }
	}

	// ===== Helpers =====

	private static Vector3 IndexToWorldXYCenter( Board board, int idx )
	{
		board.FromIndex( idx, out int x, out int y, out int z );
		float ts = GameConstants.Map.TILESIZE;
		return new Vector3(
			x * ts + ts * 0.5f,
			y * ts + ts * 0.5f,
			z * GameConstants.Map.LAYERHEIGHT // base layer offset only
		);
	}

	/// <summary>
	/// Preferred: tile center with Z from vertical trace (fallbacks to heightmap/flat).
	/// </summary>
	private Vector3 WorldCenterWithTraceZ( Character u, int boardIdx )
	{
		var baseCenter = IndexToWorldXYCenter( u.Board, boardIdx );
		if ( UseTraceZ )
		{
			float hitZ = TraceZAtXY( u, baseCenter, baseCenter.z );
			if ( !float.IsNaN( hitZ ) )
				return baseCenter.WithZ( hitZ + StandOff );
		}

		// Heightmap fallback (optional)
		if ( HeightMap != null )
		{
			u.Board.FromIndex( boardIdx, out int x, out int y, out int z );
			float hz = UseVisualHeight
				? HeightMap.GetHeightMeters( x, y ) * HeightScale
				: HeightMap.GetHeightClass( x, y ) * HeightMap.MetersPerLevel * HeightScale;
			return baseCenter.WithZ( z * GameConstants.Map.LAYERHEIGHT + hz + StandOff );
		}

		// Last resort: base layer Z
		return baseCenter + Vector3.Up * StandOff;
	}

	/// <summary>
	/// Returns traced Z at given XY (using baseZ for ray start/end band).
	/// NaN if no hit.
	/// </summary>
	private float TraceZAtXY( Character u, Vector3 xyWithBaseZ, float baseZ )
	{
		var start = xyWithBaseZ.WithZ( baseZ + MathF.Abs( TraceUp ) );
		var end = xyWithBaseZ.WithZ( baseZ - MathF.Abs( TraceDown ) );

		var trb = Scene.Trace.Ray( start, end ).IgnoreGameObject( u.GameObject );
		if ( IgnoreTags != null )
		{
			foreach ( var t in IgnoreTags )
				trb = trb.WithoutTags( t );
		}

		var tr = trb.Run();
		return tr.Hit ? tr.HitPosition.z : float.NaN;
	}

	// -------- Legacy: retained for compatibility if you toggle UseTraceZ off --------
	public Vector3 WorldCenterWithHeight( Board board, int idx )
	{
		board.FromIndex( idx, out int x, out int y, out int z );

		float ts = GameConstants.Map.TILESIZE;
		float baseZ = z * GameConstants.Map.LAYERHEIGHT;
		float hz = 0f;

		if ( HeightMap != null )
		{
			if ( UseVisualHeight )
				hz = HeightMap.GetHeightMeters( x, y ) * HeightScale;
			else
				hz = HeightMap.GetHeightClass( x, y ) * HeightMap.MetersPerLevel * HeightScale;
		}

		return new Vector3(
			x * ts + ts * 0.5f,
			y * ts + ts * 0.5f,
			baseZ + hz
		);
	}
}


public interface IMovementScheduler
{
	IMoveTicket Enqueue( Character unit, List<int> path, float? speedOverride = null );
	void Cancel( Character unit );
}

public interface IMoveTicket
{
	bool IsDone { get; }
	bool WasCanceled { get; }
	void Cancel();
	event Action? Completed;
	Task WhenCompleted { get; }
}

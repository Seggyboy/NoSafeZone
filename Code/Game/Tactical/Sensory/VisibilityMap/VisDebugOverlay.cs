using Sandbox;
using System;

public sealed class VisDebugOverlay : Component
{
	public enum TargetSide { Both, Player, Enemy }

	[Property] public Board Board { get; set; }
	[Property] public VisibilityMap PlayerVis { get; set; }
	[Property] public VisibilityMap EnemyVis { get; set; }
	[Property] public FogOfWar Fow { get; set; }

	[Property] public TargetSide Target { get; set; } = TargetSide.Both;

	[Property] public bool EnabledOverlay { get; set; } = true;
	[Property] public bool ShowPlayerMemory { get; set; } = true;
	[Property] public bool ShowEnemyMemory { get; set; } = false;
	[Property] public float UpdateInterval { get; set; } = 0.15f;

	[Property] public float TileInset = 0.15f;
	[Property] public float Elevation = 6f;
	[Property] public bool ShowLetters = false; // draw "P/E" text flag

	private TimeSince _since;

	protected override void OnUpdate()
	{
		if ( !EnabledOverlay ) return;
		if ( Board == null || Fow == null || PlayerVis == null || EnemyVis == null ) return;
		if ( _since < UpdateInterval ) return;
		_since = 0;

		int z = Math.Clamp( Fow.ActiveZ, 0, Math.Max( 0, Board.Height - 1 ) );
		int W = Board.Width, L = Board.Length, stride = W * L;
		int start = z * stride, end = start + stride;

		float ts = GameConstants.Map.TILESIZE > 0 ? GameConstants.Map.TILESIZE : 64f;
		float layerH = GameConstants.Map.LAYERHEIGHT;
		float half = (ts * 0.5f) - TileInset;

		for ( int i = start; i < end; i++ )
		{
			// Grid coords from linear index
			int local = i - start;
			int x = local % W;
			int y = local / W;

			bool pNow = Safe( PlayerVis.VisibleNow, i );
			bool eNow = Safe( EnemyVis.VisibleNow, i );
			byte pMem = Safe( PlayerVis.SeenEver, i ) ? PlayerVis.SeenEver[i] : (byte)0;
			byte eMem = Safe( EnemyVis.SeenEver, i ) ? EnemyVis.SeenEver[i] : (byte)0;

			// Apply target filter
			switch ( Target )
			{
				case TargetSide.Player:
					eNow = false; eMem = 0;
					break;
				case TargetSide.Enemy:
					pNow = false; pMem = 0;
					break;
				case TargetSide.Both:
				default:
					break;
			}

			Color? outline = null;
			if ( pNow && eNow ) outline = Color.Yellow;
			else if ( pNow ) outline = Color.Green;
			else if ( eNow ) outline = Color.Red;

			// Tile center (data-driven)
			Vector3 center = new Vector3( (x + 0.5f) * ts, (y + 0.5f) * ts, (z * layerH) + Elevation );

			if ( outline.HasValue )
			{
				DrawTileOutline( center, half, outline.Value, UpdateInterval );
				DrawTileCross( center, half, outline.Value, UpdateInterval ); // hint �fill�
			}

			// Memory outlines (only when not currently visible)
			if ( ShowPlayerMemory && !pNow && pMem > 0 && Target != TargetSide.Enemy )
				DrawTileOutline( center + Vector3.Up * 0.25f, half, Color.Blue, UpdateInterval );

			if ( ShowEnemyMemory && !eNow && eMem > 0 && Target != TargetSide.Player )
				DrawTileOutline( center + Vector3.Up * 0.25f, half, Color.Red, UpdateInterval );

			if ( ShowLetters )
			{
				string label =
					(pNow ? "P" : "") +
					(eNow ? "E" : "") +
					((!pNow && pMem > 0 && Target != TargetSide.Enemy) ? "m" : "") +
					((!eNow && eMem > 0 && Target != TargetSide.Player) ? "n" : "");
				if ( label.Length > 0 )
					DebugOverlay.Text( center + Vector3.Up * 6f, label, size: 20, duration: UpdateInterval );
			}
		}
	}

	// ---- Drawing helpers ----

	public void DrawTileOutline( Vector3 center, float half, Color c, float duration )
	{
		var a = center + new Vector3( -half, -half, 0 );
		var b = center + new Vector3( half, -half, 0 );
		var d = center + new Vector3( -half, half, 0 );
		var e = center + new Vector3( half, half, 0 );

		DebugOverlay.Line( a, b, color: c, duration: duration, transform: default, overlay: true );
		DebugOverlay.Line( b, e, color: c, duration: duration, transform: default, overlay: true );
		DebugOverlay.Line( e, d, color: c, duration: duration, transform: default, overlay: true );
		DebugOverlay.Line( d, a, color: c, duration: duration, transform: default, overlay: true );
	}

	public void DrawTileCross( Vector3 center, float half, Color c, float duration )
	{
		var a = center + new Vector3( -half, -half, 0 );
		var b = center + new Vector3( half, half, 0 );
		var d = center + new Vector3( -half, half, 0 );
		var e = center + new Vector3( half, -half, 0 );

		DebugOverlay.Line( a, b, color: c, duration: duration, transform: default, overlay: true );
		DebugOverlay.Line( d, e, color: c, duration: duration, transform: default, overlay: true );
	}

	// ---- Safe access ----

	static bool Safe( bool[] arr, int i ) => arr != null && (uint)i < (uint)arr.Length && arr[i];
	static bool Safe( byte[] arr, int i ) => arr != null && (uint)i < (uint)arr.Length;
}

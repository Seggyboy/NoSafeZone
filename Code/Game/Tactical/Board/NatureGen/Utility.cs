using System;
using System.Collections.Generic;
using Sandbox;

public static class PoissonDisk2D
{
	// Returns positions in *tile coordinates* (x,y). Convert to world with your TileSize and Z as needed.
	// cellSize: typically radius / sqrt(2). k: attempts per active sample (default 30).
	public static List<Vector2> Generate( int width, int height, float radius, int k = 30 )
	{
		float cell = radius / MathF.Sqrt( 2f );
		int gw = Math.Max( 1, (int)MathF.Ceiling( width / cell ) );
		int gh = Math.Max( 1, (int)MathF.Ceiling( height / cell ) );
		var grid = new int[gw * gh];
		Array.Fill( grid, -1 );

		var samples = new List<Vector2>( 1024 );
		var active = new List<int>( 128 );
		var rand = Game.Random;
		
		// seed
		var p0 = new Vector2( rand.Float( 0, width ), rand.Float( 0, height ) );
		samples.Add( p0 );
		active.Add( 0 );
		SetGrid( p0, 0 );

		while ( active.Count > 0 )
		{
			int aidx = active[rand.Next( active.Count )];
			var a = samples[aidx];
			bool found = false;

			for ( int i = 0; i < k; i++ )
			{
				float ang = rand.Float( 0f, MathF.Tau );
				float r = radius * (1f + rand.Float()); // [r,2r)
				var p = a + new Vector2( MathF.Cos( ang ), MathF.Sin( ang ) ) * r;

				if ( p.x < 0 || p.x >= width || p.y < 0 || p.y >= height ) continue;

				if ( IsFree( p, radius ) )
				{
					int idx = samples.Count;
					samples.Add( p );
					active.Add( idx );
					SetGrid( p, idx );
					found = true;
					break;
				}
			}

			if ( !found )
			{
				// retire
				int last = active[^1];
				active.RemoveAt( active.Count - 1 );
				if ( aidx < active.Count ) active[aidx] = last;
			}
		}
		return samples;

		bool IsFree( Vector2 p, float rad )
		{
			int gx = (int)(p.x / cell);
			int gy = (int)(p.y / cell);
			for ( int yy = Math.Max( gy - 2, 0 ); yy <= Math.Min( gy + 2, gh - 1 ); yy++ )
				for ( int xx = Math.Max( gx - 2, 0 ); xx <= Math.Min( gx + 2, gw - 1 ); xx++ )
				{
					int id = grid[xx + yy * gw];
					if ( id < 0 ) continue;
					if ( Vector2.DistanceBetween( p, samples[id] ) < rad ) return false;
				}
			return true;
		}

		void SetGrid( Vector2 p, int id )
		{
			int gx = (int)(p.x / cell);
			int gy = (int)(p.y / cell);
			grid[gx + gy * gw] = id;
		}
	}
}

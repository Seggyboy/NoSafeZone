using System.Runtime.CompilerServices;

public static class GridIndex
{
	[MethodImpl( MethodImplOptions.AggressiveInlining )]
	public static int Index( int x, int y, int z, int width, int length )
		=> x + y * width + z * (width * length);

	public static void FromIndex( int i, int width, int length, out int x, out int y, out int z )
	{
		int strideZ = width * length;
		z = i / strideZ;
		int rem = i - z * strideZ;
		y = rem / width;
		x = rem - y * width;
	}
}

using System.Collections.Generic;

public sealed class OrderQueue : Component
{
	private readonly Queue<object> _pending = new();
	private object? _active;

	/// Enqueue a new order (ICommand or ILongCommand)
	public void Enqueue( object order ) => _pending.Enqueue( order );

	/// Cancel whatever’s currently active
	public void CancelActive( Character unit, CommandContext ctx )
	{
		if ( _active is ILongCommand lc )
			lc.Cancel( unit, ctx );
		_active = null;
	}



	/// Called once per frame to process queue
	public void Tick( Character unit, CommandContext ctx )
	{
		// If nothing is active, start the next order
		if ( _active == null && _pending.Count > 0 )
		{
			_active = _pending.Dequeue();
			if ( _active is ILongCommand lc ) lc.Begin( unit, ctx );
			else if ( _active is ICommand c ) { c.Execute( unit ); _active = null; }
		}

		// If there’s a long-running order, update it
		if ( _active is ILongCommand longCmd )
		{
			bool done = longCmd.Update( unit, ctx );
			if ( done ) _active = null; // finished → pop it
		}
	}
}

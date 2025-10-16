// Commands for Characters
public interface ICommand
{
	void Execute( Character unit );
}



public sealed class ShootOrder(Vector3 targetPosition) : ICommand
{
	public void Execute( Character unit ) => unit.ShootAt( targetPosition );

}

public sealed class CrouchOrder() : ICommand
{
	public void Execute( Character unit )
	{
		//unit.Crouch todo
	}
}


public sealed class ReloadOrder() : ICommand
{
	public void Execute( Character unit ) => unit.Reload();
}

public sealed class FaceOrder(int index, float t) : ICommand
{
	public void Execute( Character unit ) => unit.FaceIndexAsync( index, t );
}


// Long commands
public interface ILongCommand
{
	void Begin( Character unit, CommandContext ctx );
	bool Update( Character unit , CommandContext ctx); // return true when done
	void Cancel( Character unit , CommandContext ctx);
}

public sealed class MoveToOrder : ILongCommand
{
	private readonly int _destIdx;
	private IMoveTicket? _ticket;
	private bool _begun;

	public MoveToOrder( int destIdx ) => _destIdx = destIdx;

	public void Begin( Character unit, CommandContext ctx )
	{
		if ( _begun ) return; _begun = true;

		if ( unit.Board is null || !unit.Board.IsValidIndex( _destIdx ) ) return;
		if ( _destIdx == unit.CurrentIndex || unit.TimeUnits <= 0 ) return;

		var path = ctx.Pathfinder.FindPathIndices( unit.CurrentIndex, _destIdx, useReserve: false );
		if ( path is null || path.Count < 2 ) return;

		unit.ModelRenderer?.Set( "walk", true );
		_ticket = ctx.Movement.Enqueue( unit, path, speedOverride: 350f );
	}

	public bool Update( Character unit, CommandContext ctx )
	{
		if ( !_begun ) Begin( unit, ctx );
		if ( _ticket == null ) { unit.ModelRenderer?.Set( "walk", false ); unit.MaybeRefreshVis(); return true; }
		if ( _ticket.IsDone || _ticket.WasCanceled )
		{
			unit.ModelRenderer?.Set( "walk", false );
			unit.MaybeRefreshVis();
			return true;
		}
		return false;
	}

	public void Cancel( Character unit, CommandContext ctx )
	{
		_ticket?.Cancel();
		unit.ModelRenderer?.Set( "walk", false );
	}
}




public sealed class CommandContext
{
	public IMovementScheduler Movement { get; }
	public IPathfinder Pathfinder { get; }
	//public IAudioBus Audio { get; }   // optional

	public CommandContext( IMovementScheduler movement, IPathfinder pathfinder )
	{
		Movement = movement;
		Pathfinder = pathfinder;

	}
}


public sealed class CommandSystem : Component
{
	private IMovementScheduler _move = default!;
	private IPathfinder _path = default!;
	//private IAudioBus _audio = default!;

	protected override void OnStart()
	{
		_move = Scene.GetAllComponents<MovementScheduler>().FirstOrDefault(); // implements IMovementScheduler
		_path = Scene.GetAllComponents<AStarPathfinderAdapter>().FirstOrDefault(); // implements IPathfinder
		//_audio = Scene.GetAllComponents<IAudioBus>().FirstOrDefault();
	}

	protected override void OnUpdate()
	{
		var ctx = new CommandContext( _move, _path );
		

		foreach ( var unit in Scene.GetAllComponents<Character>() )
			unit.Components.Get<OrderQueue>()?.Tick( unit, ctx );
	}
}

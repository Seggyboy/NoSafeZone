using System;

public sealed class SpecialTraitTracker : Component
{
	private Dictionary<string, float> traits = new();

	public void Set( string trait, float value ) => traits[trait] = value;

	public void Modify( string trait, float delta )
	{
		if ( !traits.ContainsKey( trait ) ) traits[trait] = 0;
		traits[trait] += delta;
	}

	public float Get( string trait ) => traits.TryGetValue( trait, out var value ) ? value : 0f;

	public void DecayAll( float amountPerHour )
	{
		foreach ( var key in traits.Keys.ToList() )
		{
			traits[key] = MathF.Max( 0, traits[key] - amountPerHour );
		}
	}
}

///
/// Example event creation.
/// JSON file says SETSPECIAL "SECURITY" +5
///  These modifiers reduce chances of certain things occuring.
///  All modifiers are by default at 0, so all events are free game at the start
/// SPECIALCONDITION:SECURITY: 5. ----> Evaluated to only execute if Security is > 5.
///	SPECIALCONDITION:SECURITY: -5. ----> Evaluated to only execute if Security is < 5.
/// Maybe can be used for branching outcomes on certain choices?
/// I'll come back to this later. This is outside my current scope.
/// 
/// 
/// 
/// 
/// 
/// 
/// 
///

using Sandbox;
using Sandbox.Modals;

using Sandbox;
using System.Threading.Tasks;

public sealed class SoldierTracker : Component
{
	[Property] public Headquarters HQ = new();

	[Property] public List<Soldier> AllSoldiers = new();
	[Property] private List<Soldier> Leaders => HQ.Leaders.Values.ToList();
	[Property] VehicleRenderer VehicleRenderer;

	[Property] public bool Initialized { get; private set; } = false;

	[Property] public int SoldierCount => AllSoldiers.Count;

	public void AddSoldier( Soldier soldier )
	{
		if ( soldier == null || AllSoldiers.Contains( soldier ) )
			return;

		AllSoldiers.Add( soldier );
	}

	protected override void OnEnabled()
	{
		GameObject.Flags |= GameObjectFlags.DontDestroyOnLoad;
		VehicleRenderer = Scene.GetAllComponents<VehicleRenderer>().FirstOrDefault();
		Initialize();
		
	}

	public async Task Initialize()
	{
		if( !Initialized )
		{
			Initialized = true;
			await Task.Delay( 500 );
			InitializeTracker();
			AssignSoldiersToVehicle();
		}

		


	}

	public void TravelOneHour(int milesThisHour)
	{
		foreach ( Soldier soldier in AllSoldiers )
		{
			soldier.TravelOneHour(milesThisHour);
		}
	}
	[Button( "Assign Soldiers to Vehicle" )]
	public void AssignSoldiersToVehicle()
	{
		

		// Check again after attempt to assign
		if ( VehicleRenderer == null || VehicleRenderer.Vehicles.Count == 0 )
		{
			return;
		}

		Log.Info( $"Assigning {SoldierCount} soldiers to vehicles." );

		foreach (var leader in Leaders)
		{
			if ( leader == null || !leader.IsAlive || leader.CurrentVehicle != null )
				continue;
			// Find a vehicle that is not full
			var vehicle = VehicleRenderer.Vehicles.FirstOrDefault( v => v.Components.Get<Vehicle>() is Humvee humvee && !humvee.IsFull() );

			if ( vehicle != null )
			{
			
				leader.CurrentVehicle = vehicle.Components.Get<Vehicle>();
				leader.CurrentVehicle.AddOccupant( leader );
				Log.Info( $"Assigned {leader.FirstName} {leader.LastName} to vehicle {vehicle.Name}." );
			}
			else
			{
				Log.Warning( $"No available vehicles for soldier {leader.FirstName} {leader.LastName}." );
			}

		}
		foreach (var soldier in AllSoldiers)
		{

			if ( soldier == null || !soldier.IsAlive || soldier.CurrentVehicle != null )
				continue;
			// Find a vehicle that is not full
			var vehicle = VehicleRenderer.Vehicles.FirstOrDefault( v => v.Components.Get<Vehicle>() is Humvee humvee && !humvee.IsFull() );
			if (vehicle == null )
			{
				vehicle = VehicleRenderer.Vehicles.FirstOrDefault( v => v.Components.Get<Vehicle>() is LMTV lmtv && !lmtv.IsFull() );

			}
			if ( vehicle != null )
			{
				soldier.CurrentVehicle = vehicle.Components.Get<Vehicle>();
				soldier.CurrentVehicle.AddOccupant( soldier );
				//Log.Info( $"Assigned {soldier.FirstName} {soldier.LastName} to vehicle {vehicle.Name}." );
			}
			else
			{
				Log.Warning( $"No available vehicles for soldier {soldier.FirstName} {soldier.LastName}." );
			}
		}
		
	
	}

	[Button]
	public void InitializeTracker()
	{
		GameObject SoldierContainer = new GameObject( "SoldierContainer" );
		SoldierContainer.Flags |= GameObjectFlags.DontDestroyOnLoad;

		// === 1. Create HQ Roles First ===
		var hqRoles = new (SoldierTypes type, string name)[]
		{
		(SoldierTypes.PlatoonLeader, "PL"),
		(SoldierTypes.PlatoonSergeant, "PSG"),
		(SoldierTypes.RTO, "RTO"),
		(SoldierTypes.Medic, "Medic")
		};

		foreach ( var (type, name) in hqRoles )
		{
			var soldierObject = new GameObject( $"HQ_{name}" );
			soldierObject.Flags |= GameObjectFlags.DontDestroyOnLoad;
			var soldier = soldierObject.Components.Create<Soldier>();
			soldier.SetClass( type );
			AddSoldier( soldier );
			soldierObject.Parent = SoldierContainer;

			HQ.PromoteToLeader( soldier, type );
		}

		// === 2. Create Squads ===
		for ( int i = 0; i < GameConstants.Resources.MAXSQUADS; i++ )
		{
			GameObject squadContainer = new GameObject( $"Squad_{i}" );
			squadContainer.Flags |= GameObjectFlags.DontDestroyOnLoad;
			squadContainer.Parent = SoldierContainer;

			var soldierObject = new GameObject( "Soldier " + i );
			soldierObject.Flags |= GameObjectFlags.DontDestroyOnLoad;
			var soldier = soldierObject.Components.Create<Soldier>();
			soldier.SetClass( SoldierTypes.Infantry );
			soldierObject.Parent = squadContainer;
			AddSoldier( soldier );

			var squad = new Squad();
			squad.AddSoldier( soldier );
			soldier.AssignedSquad = squad;
			HQ.AddSquad( squad );
		}

		// === 3. Fill Squads Until Target Soldier Count Reached ===
		while ( SoldierCount < GameConstants.Resources.STARTINGSOLDIERS )
		{
			var soldierObject = new GameObject( "Soldier " + (SoldierCount + 1) );

			soldierObject.Flags |= GameObjectFlags.DontDestroyOnLoad;
			var soldier = soldierObject.Components.Create<Soldier>();
			soldier.SetClass( SoldierTypes.Infantry );
			AddSoldier( soldier );

			var soldierSquad = HQ.Squads.FirstOrDefault( s => s.Soldiers.Count < GameConstants.Resources.MAXSOLDIERSPERSQUAD );
			if ( soldierSquad != null )
			{
				var squadIndex = HQ.Squads.IndexOf( soldierSquad );
				GameObject squadContainer = SoldierContainer.Children.FirstOrDefault( c => c.Name == $"Squad_{squadIndex}" )
					?? new GameObject( $"Squad_{squadIndex}" );
				squadContainer.Parent = SoldierContainer;
				squadContainer.Flags |= GameObjectFlags.DontDestroyOnLoad;

				soldierObject.Parent = squadContainer;
				soldierSquad.AddSoldier( soldier );
				soldier.AssignedSquad = soldierSquad;
			}
			else
			{
				// All squads are full � soldier is unassigned (you can track separately if needed)
				soldierObject.Parent = SoldierContainer;
			}
		}
	}
}





public sealed class Soldier : Component
{
	[Property] public SkillSet Skills { get; set; } = new();
	[Property] public SoldierTypes Class { get; private set; } = SoldierTypes.Infantry;

	[Property] public string FirstName;
	[Property] public string LastName;

	[Property] public Races Race { get; set; }
	[Property] public Ranks Ranks { get; set; } = Ranks.PVT;
	[Property] public int Health { get; private set; }
	[Property] public int MaxHealth { get; private set; }
	[Property] public int TimeUnits { get; private set; }
	[Property] public int MaxTimeUnits { get; private set; }
	[Property] public int Panic { get; private set; }
	[Property] public int Aim { get; private set; }
	[Property] public int VisibleRange { get; private set; }
	[Property] public Squad AssignedSquad { get; set; }

	[Property] public Vehicle CurrentVehicle { get; set; }

	public bool IsAlive => GameObject != null && Health > 0;

	protected override void OnStart()
	{
		SetAttributes();
	}

	public void SetClass( SoldierTypes soldierClass )
	{
		Class = soldierClass;
		SetAttributes();
	}

	public void SetAttributes()
	{
		Health = (int)(100f + Skills.GetSkillLevel( SkillTypes.Vitality ) * 1.25f);
		MaxHealth = Health;

		TimeUnits = (int)(40 + Skills.GetSkillLevel( SkillTypes.Agility ) * 1.25);
		MaxTimeUnits = TimeUnits;
		Panic = 0;
		Aim = (int)Skills.GetSkillLevel( SkillTypes.Aim );
		VisibleRange = (int)(10 + Skills.GetSkillLevel( SkillTypes.Perception ) * 1.25);
		Race = Utils.GetRandomEnumValue<Races>();
		var name = NameGenerator.GetRandomName();
		var parts = name.Split( ' ', 2 );
		FirstName = parts.ElementAtOrDefault( 0 ) ?? "John";
		LastName = parts.ElementAtOrDefault( 1 ) ?? "Doe";
	}

	public void RestOneHour()
	{
		Health = (int) MathX.Clamp( Health + 5, 0, MaxHealth );
	}

	public void TravelOneHour(int milesThisHour)
	{
		int healthLoss = (milesThisHour / 20) * 3; // lose 3 health for every 20 miles traveled in an hour
		Health = (int)MathX.Clamp( Health - healthLoss, 0, MaxHealth );
	}

	public void Heal(int amount)
	{
		Health = (int)MathX.Clamp( Health + amount, 0, MaxHealth );
	}



	public void Kill()
	{
		GameObject?.Destroy();
	}
}


public class Squad
{
	public List<Soldier> Soldiers { get; private set; } = new();

	public void AddSoldier( Soldier soldier )
	{
		if ( soldier == null || Soldiers.Contains( soldier ) || Soldiers.Count >= GameConstants.Resources.MAXSOLDIERSPERSQUAD )
			return;

		if ( Soldiers.Count == 0 )
			soldier.SetClass( SoldierTypes.SquadLeader );

		Soldiers.Add( soldier );
		soldier.AssignedSquad = this;
	}

	public void RemoveSoldier( Soldier soldier )
	{
		if ( soldier == null ) return;
		Soldiers.Remove( soldier );
		if ( soldier.AssignedSquad == this )
			soldier.AssignedSquad = null;
	}

	public void AutoPromoteSquadLeader()
	{
		if ( Soldiers.Count == 0 ) return;

		var best = Soldiers
			.Where( s => s.IsAlive && s.Class != SoldierTypes.SquadLeader )
			.OrderByDescending( s => s.Skills.GetSkillLevel( SkillTypes.Leadership ) )
			.FirstOrDefault();

		if ( best != null )
			best.SetClass( SoldierTypes.SquadLeader );
	}

	public int GetAverageHealth()
	{
		if ( Soldiers.Count == 0 ) return 0;
		float totalPercent = 0;
		foreach (Soldier s in Soldiers)
		{
			if ( s.MaxHealth > 0 )
				totalPercent += ((float)s.Health / s.MaxHealth) * 100f;
		}
		return (int)(totalPercent / Soldiers.Count);
	}
		
	
}


public class Headquarters
{
	public Dictionary<SoldierTypes, Soldier> Leaders { get; set; } = new();
	public List<Squad> Squads { get; set; } = new();
	public int TotalSoldierCount
	{
		get
		{
			int squadCount = Squads.Sum( squad => squad.Soldiers.Count );
			int hqCount = Leaders.Values.Count( leader => leader != null && leader.IsValid() );
			return squadCount + hqCount;
		}
	}
	public void AddLeader( Soldier leader )
	{
		if ( leader == null || Leaders.ContainsKey( leader.Class ) )
			return;

		RemoveFromAllSquads( leader );
		Leaders[leader.Class] = leader;
		leader.SetClass( leader.Class );
	}

	public void PromoteToLeader( Soldier soldier, SoldierTypes role )
	{
		if ( soldier == null || role == SoldierTypes.None )
			return;

		if ( Leaders.TryGetValue( role, out var oldLeader ) )
		{
			oldLeader.SetClass( SoldierTypes.Infantry );
		}

		RemoveFromAllSquads( soldier );
		soldier.SetClass( role );
		Leaders[role] = soldier;
	}

	public void DemoteLeader( SoldierTypes role )
	{
		if ( !Leaders.ContainsKey( role ) ) return;

		var soldier = Leaders[role];
		soldier.SetClass( SoldierTypes.Infantry );
		Leaders.Remove( role );
	}

	public void AddSquad( Squad squad )
	{
		if ( squad != null && Squads.Count < GameConstants.Resources.MAXSQUADS )
			Squads.Add( squad );
	}

	public Squad? FindSquadForSoldier( Soldier soldier )
	{
		return Squads.FirstOrDefault( s => s.Soldiers.Contains( soldier ) );
	}

	public void RemoveFromAllSquads( Soldier soldier )
	{
		foreach ( var squad in Squads )
			squad.RemoveSoldier( soldier );
	}

	public void HandleDeath( Soldier soldier )
	{
		var hqRole = Leaders.FirstOrDefault( kvp => kvp.Value == soldier ).Key;
		if ( hqRole != SoldierTypes.None )
		{
			Leaders.Remove( hqRole );
			AutoPromoteHQLeader( hqRole );
		}

		var squad = FindSquadForSoldier( soldier );
		if ( squad != null )
		{
			squad.RemoveSoldier( soldier );

			if ( soldier.Class == SoldierTypes.SquadLeader )
				squad.AutoPromoteSquadLeader();
		}

		soldier.Kill();
	}

	public void AutoPromoteHQLeader( SoldierTypes role )
	{
		var candidates = Squads
			.SelectMany( s => s.Soldiers )
			.Where( s => s.IsAlive )
			.OrderByDescending( s => s.Skills.GetSkillLevel( SkillTypes.Leadership ) )
			.ToList();

		if ( candidates.Count > 0 )
		{
			var best = candidates[0];
			RemoveFromAllSquads( best );
			best.SetClass( role );
			Leaders[role] = best;
		}
	}
}




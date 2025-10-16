using System;

public enum ControllerStates
{

	AttackAction,
	MoveAction,
	MenuAction,
}

public enum SkillTypes
{
	None,
	Aim,
	Strength,
	Agility,
	Perception,
	Vitality,
	Leadership



}

public enum UnitTeam
{
	Player,
	AI
}

public enum ZombieUnitState { Idle, Chasing, Attacking, Hunting }

public enum EnemyType
{
	Zombie,
	Bandit

}


public enum GameStates
{
	None,
	Loading,
	Traveling,
	Tactical,
	TacticalDebrief,
	GameOver,
	Menu,
	Loadout

}

public enum SoldierTypes
{

	None,
	Infantry,
	Medic,
	RTO, // Radio Telephone Operator
	PlatoonLeader, // PL
	PlatoonSergeant, // PSG
	SquadLeader, // SL
	Marksman,
	MachineGunner,
	Engineer,
	Scout,
	AntiTank,
}

public enum Ranks
{
	PVT,
	PFC,
	SPC,
	CPL,
	SGT,
	SSG,
	SecondLieutenant,
	FirstLieutenant,
}

public enum Races
{
	White,
	Black,
	Asian,
	Hispanic,
}



public enum WallPartType
{
	Doorway,
	Door,
	StraightWall,
	CornerWall,
	Window,
	WindowFrame,
	Floor
}


public enum ZombieType
{
	Biter,
	Gasser,
	Basher,
	Skitter,
	Weasel,
}

public enum VisibilityState
{
	Visible,
	UnExplored,
	Explored,
}


using System;
using Sandbox;


public sealed class MuzzleFlash : ParticleController
{
	Random Rand = new Random();
	[Property] ParticleConeEmitter Emitter { get; set; }
	[Property] RumbleEffect RumbleEffect { get; set; }

	[Button]
	public void StartShoot()
	{
		Emitter.Enabled = true;
		RumbleEffect.Enabled = true;

	}
	[Button]
	public void StopShoot()
	{
		Emitter.Enabled = false;
		RumbleEffect.Enabled = false;
	}

	
	

}

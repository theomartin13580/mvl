using Photon.Deterministic;
using Quantum;
using System;
using System.Collections.Generic;

public unsafe class PowerupAsset : CoinItemAsset, ISoundOverrideProvider {

    public int MaxMatchingPowerStates = 0;
    public int MaxMatchingReserveState = 0;
    public PowerupState State;

    public bool SoundPlaysEverywhere;
    public SoundEffect SoundEffect = SoundEffect.Player_Sound_PowerupCollect;

#if QUANTUM_UNITY
    public UnityEngine.Sprite ReserveSprite;
#endif

    public bool AvoidPlayers;
    public FP Speed;
    public FP BounceStrength;
    public FP TerminalVelocity;
    public FP BumpedFromBelowVelocity = Constants._5_50;

    public bool FollowAnimationCurve;
    public FPAnimationCurve AnimationCurveX;
    public FPAnimationCurve AnimationCurveY;

    public sbyte StatePriority = -1, ItemPriority = -1;
    public bool EnterReserveIfOverridden = true;
    public bool Instant = false;

    public SoundEffectOverride[] SfxOverrides;

    [NonSerialized] private Dictionary<SoundEffect, SoundEffectOverride> overridesDict;
    public override void Loaded(IResourceManager resourceManager, Native.Allocator allocator) {
        base.Loaded(resourceManager, allocator);

        overridesDict = new();
        if (SfxOverrides != null) {
            foreach (var @override in SfxOverrides) {
                overridesDict[@override.SoundEffect] = @override;
            }
        }
    }

    public virtual int CountPlayersWithState(Frame f) {
        int playersWithPower = 0;
        foreach ((_, var otherPlayer) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
            // check if another player matches the powerUP state
            if (otherPlayer->HasPowerup(State)) {
                playersWithPower++;
            }
        }
        return playersWithPower;
    }

    public virtual int CountPlayersWithReserve(Frame f) {
        int playersWithPower = 0;
        foreach ((_, var otherPlayer) in f.Unsafe.GetComponentBlockIterator<MarioPlayer>()) {
            // check if the powerUP asset in reserve matches us
            if (otherPlayer->ReserveItem == this) {
                playersWithPower++;
            }
        }
        return playersWithPower;
    }

    public override bool CanSpawn(Frame f, bool fromRouletteBlock) {
        if (!base.CanSpawn(f, fromRouletteBlock)) {
            return false;
        }

        if (MaxNumberOfItems > 0 && CountItemsExisting(f) >= MaxNumberOfItems) {
            return false;
        }

        if (MaxMatchingPowerStates > 0 && CountPlayersWithState(f) >= MaxMatchingPowerStates) {
            return false;
        }

        if (MaxMatchingReserveState > 0 && CountPlayersWithReserve(f) >= MaxMatchingReserveState) {
            return false;
        }

        return true;
    }

    public SoundEffectOverride GetOverride(SoundEffect sfx) {
        overridesDict.TryGetValue(sfx, out var result);
        return result;
    }

    public virtual unsafe PowerupReserveResult Collect(Frame f, EntityRef marioEntity) {
        var mario = f.Unsafe.GetPointer<MarioPlayer>(marioEntity);

        if (f.Global->Rules.UpgradePowerups && TryUpgrade(f, marioEntity, mario, out PowerupReserveResult upgradeResult)) {
            return upgradeResult;
        }

        if (PowerupFusion.IsEnabled(f) && TryCollectFused(f, marioEntity, mario, out PowerupReserveResult fusedResult)) {
            return fusedResult;
        }

        // Reserve if it's the same item
        if (mario->CurrentPowerupState == State) {
            mario->SetReserveItem(f, this);
            return PowerupReserveResult.KeepOldReserveNew;
        }

        var previousPowerup = QuantumUtils.FindPowerupAsset(f, mario->CurrentPowerupState);
        sbyte currentPowerupStatePriority = previousPowerup != null ? previousPowerup.StatePriority : (sbyte) -1;

        // Reserve if we have a higher priority item
        if (currentPowerupStatePriority > ItemPriority) {
            mario->SetReserveItem(f, this);
            return PowerupReserveResult.KeepOldReserveNew;
        }

        OnCollected(f, marioEntity);

        mario->PreviousPowerupState = mario->CurrentPowerupState;
        mario->CurrentPowerupState = State;
        mario->IsPropellerFlying = false;
        mario->UsedPropellerThisJump = false;
        mario->IsDrilling &= mario->IsSpinnerFlying;
        mario->PropellerLaunchFrames = 0;
        mario->IsInShell = false;

        // queue a powerUP animation
        if (!Instant) {
            mario->QueuePowerupAnim(f, marioEntity, mario->PreviousPowerupState, mario->CurrentPowerupState, false, this);
        }

        if (previousPowerup != null && previousPowerup.EnterReserveIfOverridden) {
            if (mario->CurrentPowerupState != PowerupState.NoPowerup) {
                mario->SetReserveItem(f, previousPowerup);
            }
            return PowerupReserveResult.CollectNewReserveOld;
        } else {
            return PowerupReserveResult.CollectNewIgnoreOld;
        }
    }

    /// <summary>
    /// "Fuse powerups" rule, see PowerupFusion. Returns false to use the normal rules.
    /// </summary>
    private unsafe bool TryCollectFused(Frame f, EntityRef marioEntity, MarioPlayer* mario, out PowerupReserveResult result) {
        result = default;
        PowerupState current = mario->CurrentPowerupState;

        if (State == current || State == mario->FusedPowerup) {
            // Already have it: reserve
            mario->SetReserveItem(f, this);
            result = PowerupReserveResult.KeepOldReserveNew;
            return true;
        }

        bool reservedOld = false;
        if (current == PowerupState.MegaMushroom) {
            if (!PowerupFusion.IsAbility(State)) {
                return false;
            }
            // Ability while Mega: fused with the Mega (works now if it can, e.g. the Bat; otherwise after the Mega)
            reservedOld = ReserveFused(f, mario);
            OnCollected(f, marioEntity);
            mario->FusedPowerup = State;

        } else if (PowerupFusion.IsAbility(State)
            && (current == PowerupState.MiniMushroom || PowerupFusion.IsAbility(current))) {
            // New ability on top of the current state (Mini + ability, or two abilities)
            reservedOld = ReserveFused(f, mario);
            OnCollected(f, marioEntity);
            mario->FusedPowerup = State;

        } else if (State == PowerupState.MiniMushroom && PowerupFusion.IsAbility(current)) {
            // Become mini, keep the ability
            reservedOld = ReserveFused(f, mario);
            OnCollected(f, marioEntity);
            mario->FusedPowerup = current;
            mario->PreviousPowerupState = current;
            mario->CurrentPowerupState = State;
            mario->IsPropellerFlying = false;
            mario->IsInShell = false;
            if (!Instant) {
                mario->QueuePowerupAnim(f, marioEntity, mario->PreviousPowerupState, mario->CurrentPowerupState, false, this);
            }

        } else if (State == PowerupState.MegaMushroom && PowerupFusion.IsAbility(current)) {
            // Mega + ability: the ability is kept (fused) during the Mega Mushroom instead of going to the reserve
            // (Bat, BBL, fire... keep working, see PowerupFusion.IsActiveDuringMega), and comes back as the main
            // power when the Mega ends (Mushroom + fused ability -> ability, see PowerupFusion.Normalize).
            reservedOld = ReserveFused(f, mario);
            mario->FusedPowerup = current;
            OnCollected(f, marioEntity);
            mario->PreviousPowerupState = current;
            mario->CurrentPowerupState = State;
            mario->IsPropellerFlying = false;
            mario->UsedPropellerThisJump = false;
            mario->IsDrilling &= mario->IsSpinnerFlying;
            mario->PropellerLaunchFrames = 0;
            mario->IsInShell = false;
            if (!Instant) {
                mario->QueuePowerupAnim(f, marioEntity, mario->PreviousPowerupState, mario->CurrentPowerupState, false, this);
            }

        } else {
            return false;
        }

        result = reservedOld ? PowerupReserveResult.CollectNewReserveOld : PowerupReserveResult.CollectNewIgnoreOld;
        return true;
    }

    /// <summary>
    /// "Upgrade powerups" rule: collecting a power you already have (main or fused) upgrades it.
    /// </summary>
    private unsafe bool TryUpgrade(Frame f, EntityRef marioEntity, MarioPlayer* mario, out PowerupReserveResult result) {
        result = default;
        if (!PowerupFusion.IsUpgradable(State) || mario->UpgradedPowerup == State
            || (mario->CurrentPowerupState != State && mario->FusedPowerup != State)) {
            return false;
        }
        OnCollected(f, marioEntity);
        mario->UpgradedPowerup = State;
        // small "power up" flash: same state -> same state
        if (!Instant) {
            mario->QueuePowerupAnim(f, marioEntity, mario->CurrentPowerupState, mario->CurrentPowerupState, false, this);
        }
        result = PowerupReserveResult.CollectNewIgnoreOld;
        return true;
    }

    private static unsafe bool ReserveFused(Frame f, MarioPlayer* mario) {
        if (mario->FusedPowerup == PowerupState.NoPowerup) {
            return false;
        }
        PowerupAsset old = QuantumUtils.FindPowerupAsset(f, mario->FusedPowerup);
        mario->FusedPowerup = PowerupState.NoPowerup;
        if (old != null && old.EnterReserveIfOverridden) {
            mario->SetReserveItem(f, old);
            return true;
        }
        return false;
    }

    protected virtual void OnCollected(Frame f, EntityRef entity) { }
}
using Photon.Deterministic;
using Quantum;

/// <summary>
/// Custom powerups that give an ability on the powerup button (handled by SpecialPowerupSystem):
/// - BobombPower: throw lit Bob-ombs (like Bomb Smash, but explosions hurt);
/// - BatPower: swing a baseball bat (like Triple T, hits knock players back and make them drop stars/coins);
/// - BulletBillPower: fire Bullet Bills.
/// Collected like any other powerup: big Mario + the ability, lost when taking damage.
/// </summary>
public unsafe class SpecialPowerupAsset : PowerupAsset {

    // Bob-omb / Bullet Bill: entity created when using the powerup (filled in by the editor setup script)
    public AssetRef<EntityPrototype> ProjectilePrototype;
    public byte UseCooldownFrames = 40;
    public int MaxActiveProjectiles = 2;
    public FP ThrowSpeedX = 5;
    public FP ThrowSpeedY = 4;
    // Bullet Bill: speed multiplier (normal Bullet Bill = 1) and lifetime before exploding
    public FP BulletBillSpeedMultiplier = 2;
    public FP BulletBillLifetimeSeconds = 5;

    // Bat
    public byte SwingDurationFrames = 16;
    public byte HitStartFrame = 3;
    public byte HitEndFrame = 10;
    public byte SwingCooldownFrames = 24;
    public FP HitRange = 1;
    public FP HitHeight = FP._0_75;
    public FP BatLaunchSpeedX = 5;
    public FP BatLaunchSpeedY = 5;
    public int BatStarsToDrop = 1;

    // Bounce: jumps are higher; landing while holding jump (or from a ground pound) bounces you up
    // (x normal jump speed, then x1.5 when jump is held, like the bouncy tiles)
    public FP BounceJumpMultiplier = FP._1_10 + FP._0_05;
    public FP BounceLandingMultiplier = FP._0_75 + FP._0_10 + FP._0_05;
    public FP BounceGroundpoundMultiplier = FP._1_10;

    // Boo: invisible + intangible for other players, on the powerup button
    public FP BooDurationSeconds = 3;
    public FP BooCooldownSeconds = 8; // counted from activation

    // Magnet: pulls loose coins / stars, collects nearby coins
    public FP MagnetCoinRadius = FP._3 + FP._0_50;
    public FP MagnetStarRadius = FP._2 + FP._0_50;
    public FP MagnetCollectRadius = FP._1_50;
    public FP MagnetPullSpeed = 9;

    // Spiny: players who stomp you get hurt instead (Starman / Mega excepted)
    public FP SpinyBounceSpeed = 6;

    // More powerups (see MorePowerups). Red shell / Piranha use ProjectilePrototype, MaxActiveProjectiles, UseCooldownFrames.
    public FP PowRangeX = 10;
    public FP PowRangeY = 6;
    public FP PowLaunchSpeed = 6;
    public FP RedShellSeconds = 4;
    public FP CapeBoostSpeed = FP._0_50 * 13;
    public FP CapeGlideFallSpeed = FP._1_50;
    public FP CapeGlideSpeed = 5;
    public FP WarpCooldownSeconds = 15;
    public FP PipeCooldownSeconds = 3;
    public FP IceShieldSeconds = 2;
    public FP IceShieldCooldownSeconds = 8;
    public FP GoldCoinMinSpeed = 2;
    public int GoldCoinFrames = 45;
    public int GoldCoinFramesUpgraded = 25;
    public FP StickyBombSeconds = 3;
    public FP PiranhaSeconds = 8;
    public FP PiranhaCooldownSeconds = 2;
    public FP CloudSeconds = FP._1_50;
    public int CloudUses = 3;
    public int CloudUsesUpgraded = 5;
    public FP CloudJumpSpeed = 7;
    public FP FireSnakeMinSpeed = 3;
    public byte FireSnakeFrames = 14;
    public byte FireSnakeFramesUpgraded = 8;
}

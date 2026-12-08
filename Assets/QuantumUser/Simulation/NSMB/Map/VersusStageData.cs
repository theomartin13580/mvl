using Photon.Deterministic;
using Quantum;
using Quantum.Profiling;
using System;
using System.Collections.Generic;
using UnityEngine;

public unsafe class VersusStageData : AssetObject, ISoundOverrideProvider {

    //---Properties
    public FPVector2 StageWorldMin => new FPVector2(TileOrigin.X, TileOrigin.Y) / 2 + TilemapWorldPosition;
    public FPVector2 StageWorldMax => new FPVector2(TileOrigin.X + TileDimensions.X, TileOrigin.Y + TileDimensions.Y) / 2 + TilemapWorldPosition;
    public FPVector2 StageWorldMidpoint => (StageWorldMin + StageWorldMax) / 2;

    //---Serialized
    [Header("-- Information")]
    public bool ShowAuthorAndComposer;
    public string StageAuthor;
    public string MusicComposer;
    public string TranslationKey;
    public string GroupingTranslationKey;
    public string DiscordStageImage;
    public int SortOrder;
#if QUANTUM_UNITY
    public Sprite Icon;
    public GameObject MainMenuPreviewPrefab;
#endif

    [Header("-- Tilemap")]
    public bool OverrideAutomaticTilemapSettings;
    public IntVector2 TileDimensions;
    public IntVector2 TileOrigin;
    public FPVector2 TilemapWorldPosition;
    public bool IsWrappingLevel = true;
    // Vertical wrap: falling below the bottom teleports to the top (and vice versa). No pit deaths on these maps.
    public bool IsVerticalWrappingLevel;
    public bool ExtendCeilingHitboxes = false;

    [Header("-- Spawnpoint")]
    public FPVector2 Spawnpoint;
    public FPVector2 SpawnpointArea;

    [Header("-- Camera")]
    public bool OverrideAutomaticCameraSettings;
    public FPVector2 CameraMinPosition;
    public FPVector2 CameraMaxPosition;
    // Multiplies the camera size: 1 = default (DS-like) zoom, 1.5 = shows 50% more of the map.
    public FP CameraZoomOut = FP._1;
    // Camera axis locks: a locked axis stays at FixedCameraPosition, an unlocked axis follows the player.
    // Lock X only = vertical tower (camera goes up/down). Lock both = fully fixed camera.
    public bool LockCameraX, LockCameraY;
    public FPVector2 FixedCameraPosition;

    [Header("-- UI")]
    public ColorRGBA UIColor = new(24, 178, 170);
    public bool HidePlayersOnMinimap;

    [Header("-- Coin Items")]
    public List<AssetRef<CoinItemAsset>> BannedCoinItems;

    [Header("---Sound Overrides")]
    public SoundEffectOverride[] SfxOverrides;

    [Header("-- Music")]
    public AssetRef<LoopingMusicData>[] MainMusic;
    public AssetRef<LoopingMusicData> InvincibleMusic;
    public AssetRef<LoopingMusicData> MegaMushroomMusic;

    [HideInInspector] public StageTileInstance[] TileData;
    [HideInInspector] public FPVector2[] BigStarSpawnpoints;

    [NonSerialized] private Dictionary<SoundEffect, SoundEffectOverride> overridesDict;
    public SoundEffectOverride GetOverride(SoundEffect sfx) {
        if (overridesDict == null) {
            overridesDict = new();
            if (SfxOverrides != null) {
                foreach (var @override in SfxOverrides) {
                    overridesDict[@override.SoundEffect] = @override;
                }
            }
        }
        overridesDict.TryGetValue(sfx, out var result);
        return result;
    }

    public AssetRef<LoopingMusicData> GetCurrentMusic(Frame f) {
        // New maps may not have any music configured yet: play nothing instead of crashing.
        if (MainMusic == null || MainMusic.Length == 0) {
            return default;
        }
        return MainMusic[f.Global->TotalGamesPlayed % MainMusic.Length];
    }

    public FPVector2 GetWorldSpawnpointForPlayer(int playerIndex, int totalPlayers) {
        FP comp = ((FP) playerIndex / totalPlayers) * 2 * FP.Pi + FP.PiOver2 + (FP.Pi / (2 * totalPlayers));
        FP scale = (FP._2 - ((FP) totalPlayers + 1) / totalPlayers) * SpawnpointArea.X;

        FPVector2 offset = new(
            FPMath.Sin(comp) * scale,
            FPMath.Cos(comp) * (totalPlayers > 2 ? scale * SpawnpointArea.Y: 0)
        );

        FPVector2 result = Spawnpoint + offset;
        result.Y -= FP._0_50;
        return result;
    }
    
    public StageTileInstance GetTileRelative(Frame f, IntVector2 tile) {
        if (IsWrappingLevel) {
            tile.X = QuantumUtils.Modulo(tile.X, TileDimensions.X);
        }

        // Outside the map: empty. (Without the X check, on non-wrapping levels a tile past the left/right edge
        // read a tile of the neighbouring row instead = invisible solid ground outside the map.)
        if (tile.Y < 0 || tile.Y >= TileDimensions.Y || tile.X < 0 || tile.X >= TileDimensions.X) {
            return default;
        }

        return f.StageTiles[tile.X + tile.Y * TileDimensions.X];
    }

    public StageTileInstance GetTileWorld(Frame f, FPVector2 worldPosition) {
        return GetTileRelative(f, QuantumUtils.WorldToRelativeTile(this, worldPosition));
    }

    public void SetTileRelative(Frame f, IntVector2 tilePosition, StageTileInstance tile) {
        if (IsWrappingLevel) {
            tilePosition.X = QuantumUtils.Modulo(tilePosition.X, TileDimensions.X);
        } else if (tilePosition.X < 0 || tilePosition.X >= TileDimensions.X) {
            return; // outside the map (would otherwise change a tile of the neighbouring row)
        }
        int index = tilePosition.X + tilePosition.Y * TileDimensions.X;
        if (index < 0 || index >= f.StageTilesLength) {
            return;
        }

        f.StageTiles[index] = tile;
        f.Signals.OnTileChanged(tilePosition, tile);
        f.Events.TileChanged(tilePosition + TileOrigin, tile);
    }

    public void ResetStage(Frame f, bool full) {
        using var scope = HostProfiler.Start("VersusStageData.ResetStage");
        StageTileInstance* stageTiles = f.StageTiles;

        for (int i = 0; i < TileData.Length; i++) {
            ref StageTileInstance newTile = ref TileData[i];
            if (!stageTiles[i].Equals(newTile)) {
                using var callbackScope = HostProfiler.Start("VersusStageData.ExecuteCallbacks");
                int x = i % TileDimensions.X;
                int y = i / TileDimensions.X;
                IntVector2 tile = new(x, y);
                f.Signals.OnTileChanged(tile, newTile);
                f.Events.TileChanged(tile + TileOrigin, newTile);
            }
            stageTiles[i] = newTile;
        }
        f.Signals.OnStageReset(full);
    }
}
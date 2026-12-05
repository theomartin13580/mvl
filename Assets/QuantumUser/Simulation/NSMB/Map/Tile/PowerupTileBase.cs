using Photon.Deterministic;

namespace Quantum {
    public unsafe abstract class PowerupTileBase : BreakableBrickTile {

        public StageTileInstance resultTile;

        public override bool Interact(Frame f, EntityRef entity, InteractionDirection direction, IntVector2 tilePosition, StageTileInstance tileInstance, out bool playBumpSound) {
            if (base.Interact(f, entity, direction, tilePosition, tileInstance, out playBumpSound)) {
                return true;
            }

            bool allowSelfDamage = false;
            if (!f.Unsafe.TryGetPointer(entity, out MarioPlayer* mario)
                && f.Unsafe.TryGetPointer(entity, out Koopa* koopa)
                && koopa->IsKicked
                && f.Unsafe.TryGetPointer(entity, out Holdable* holdable)
                && f.Exists(holdable->PreviousHolder)) {

                // Talk to my dad, his name is mario :)
                f.Unsafe.TryGetPointer(holdable->PreviousHolder, out mario);
                entity = holdable->PreviousHolder;
                allowSelfDamage = true;
            }

            if (mario == null) {
                playBumpSound = true;
                return false;
            }

            // Gamemodes without items: the block is still used up, but nothing comes out.
            AssetRef<EntityPrototype> prefab = GamemodeAsset.AreItemsDisabled(f)
                ? default
                : GetItemAsset(f, entity, mario).Prefab;
            Bump(f, null, tilePosition, resultTile, direction, entity, allowSelfDamage, prefab);
            playBumpSound = false;
            return false;
        }

        public abstract CoinItemAsset GetItemAsset(Frame f, EntityRef marioEntity, MarioPlayer* mario);
    }
}
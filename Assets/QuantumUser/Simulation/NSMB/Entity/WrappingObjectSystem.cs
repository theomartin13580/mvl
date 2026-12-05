using Photon.Deterministic;

namespace Quantum {
    public unsafe class WrappingObjectSystem : SystemMainThreadFilterStage<WrappingObjectSystem.Filter> {
        public struct Filter {
            public EntityRef Entity;
            public Transform2D* Transform;
            public WrappingObject* WrapObject;
        }

        public override void Update(Frame f, ref Filter filter, VersusStageData stage) {
            // Horizontal wrap (left <-> right)
            FPVector2 newPosition = QuantumUtils.WrapWorld(stage, filter.Transform->Position, out QuantumUtils.WrapDirection wrap);
            bool teleport = wrap != QuantumUtils.WrapDirection.NoWrap;

            // Vertical wrap (bottom <-> top), only on maps that enable it.
            // Dead players are left alone so their death animation doesn't loop around the map.
            if (stage.IsVerticalWrappingLevel
                && !(f.Unsafe.TryGetPointer(filter.Entity, out MarioPlayer* mario) && mario->IsDead)) {

                FP height = stage.TileDimensions.Y * FP._0_50;
                if (height > 0) {
                    if (newPosition.Y < stage.StageWorldMin.Y) {
                        newPosition.Y += height;
                        teleport = true;
                    } else if (newPosition.Y > stage.StageWorldMax.Y + FP._0_50) {
                        // Small margin so standing on the very top row of tiles doesn't trigger the wrap.
                        newPosition.Y -= height;
                        teleport = true;
                    }
                }
            }

            if (teleport) {
                filter.Transform->Teleport(f, newPosition);
            }
        }
    }
}

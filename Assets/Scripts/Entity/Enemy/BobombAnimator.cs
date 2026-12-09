using NSMB.Sound;
using NSMB.Utilities;
using NSMB.Utilities.Extensions;
using Quantum;
using UnityEngine;
using static NSMB.Utilities.QuantumViewUtils;

namespace NSMB.Entities.Enemies {
    public unsafe class BobombAnimator : QuantumEntityViewComponent {

        //---Static Variables
        private static readonly int ParamLit = Animator.StringToHash("lit");
        private static readonly int ParamTurnaround = Animator.StringToHash("turnaround");
        private static readonly int ParamFlashAmount = Shader.PropertyToID("FlashAmount");

        //---Serialized Variables
        [SerializeField] private SoundEffectPlayer sfx;
        [SerializeField] private SpriteRenderer sRenderer;
        [SerializeField] private Animator animator;
        [SerializeField] private GameObject explosionPrefab;
        public GameObject ExplosionPrefab => explosionPrefab;

        //---Private Variables
        private MaterialPropertyBlock mpb;
        private Vector3 baseScale = Vector3.zero;
        private float explosionScale = 1f;

        public void OnValidate() {
            this.SetIfNull(ref sRenderer, UnityExtensions.GetComponentType.Children);
            this.SetIfNull(ref animator, UnityExtensions.GetComponentType.Children);
            this.SetIfNull(ref sfx);
        }

        public void Start() {
            QuantumEvent.Subscribe<EventBobombExploded>(this, OnBobombExploded, FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventBobombLit>(this, OnBobombLit, FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventPlayComboSound>(this, OnPlayComboSound, FilterOutReplayFastForward);
            QuantumEvent.Subscribe<EventGameEnded>(this, OnGameEnded);
            QuantumCallback.Subscribe<CallbackGameResynced>(this, OnGameResynced);
        }

        public override void OnUpdateView() {
            Frame f = PredictedFrame;
            if (!f.Exists(EntityRef)) {
                return;
            }

            if (f.Global->GameState >= GameState.Ended) {
                animator.speed = 0;
                return;
            }

            var freezable = f.Unsafe.GetPointer<Freezable>(EntityRef);
            if (freezable->IsFrozen(f)) {
                animator.speed = 0;
                sfx.Stop();
                return;
            } else {
                animator.speed = 1;
            }

            var bobomb = f.Unsafe.GetPointer<Bobomb>(EntityRef);
            var enemy = f.Unsafe.GetPointer<Enemy>(EntityRef);
            var holdable = f.Unsafe.GetPointer<Holdable>(EntityRef);

            bool lit = bobomb->CurrentDetonationFrames > 0;
            animator.SetBool(ParamLit, lit);

            if (mpb == null) {
                sRenderer.GetPropertyBlock(mpb = new());
            }
            if (!lit) {
                mpb.SetFloat(ParamFlashAmount, 0);
            } else {
                float detonationTimer = bobomb->CurrentDetonationFrames / 60f;
                float redOverlayPercent = 5.39f / (detonationTimer + 2.695f) * 10f % 1f;
                mpb.SetFloat(ParamFlashAmount, redOverlayPercent);
            }

            // Bodge...
            // Fuck whoever wrote this, they REALLY wanted to mess UP my respawn code >:(
            if (!enemy->IsAlive && enemy->RespawnTimer > enemy->RespawnSparklesTimer + 1) {
                sfx.Stop();
            }

            sRenderer.SetPropertyBlock(mpb);
            UpdateBombSmashLook(f, bobomb, lit);
            sRenderer.enabled = enemy->IsActive;
            sRenderer.flipX = !enemy->FacingRight;

            Vector3 modifiedZ = transform.position;
            if (f.Exists(holdable->Holder)) {
                modifiedZ.z = -4.1f;
            }
            transform.position = modifiedZ;

            if (enemy->IsDead) {
                transform.rotation *= Quaternion.Euler(0, 0, 400f * (enemy->FacingRight ? -1 : 1) * Time.deltaTime);
            } else {
                transform.rotation = Quaternion.identity;
            }
        }

        /// <summary>
        /// Bomb Smash: special bombs are tinted (and the Mega one is bigger), pickups float and glow,
        /// and every lit bomb swells a little during its last second.
        /// </summary>
        private void UpdateBombSmashLook(Frame f, Bobomb* bobomb, bool lit) {
            Transform spriteTransform = sRenderer.transform;
            if (baseScale == Vector3.zero) {
                baseScale = spriteTransform.localScale;
            }

            byte type = 0;
            bool pickup = false;
            if (f.Unsafe.TryGetPointer(EntityRef, out BombPickup* bombPickup)) {
                type = bombPickup->Type;
                pickup = true;
            } else if (f.Unsafe.TryGetPointer(EntityRef, out SpecialBomb* special)) {
                type = special->Type;
            }

            Color tint = type switch {
                1 => new Color(1f, 0.45f, 0.45f),   // Mega: red
                2 => new Color(0.55f, 0.9f, 1f),    // Ice: light blue
                3 => new Color(0.6f, 1f, 0.45f),    // Sticky: green
                4 => new Color(1f, 0.75f, 0.3f),    // Cluster: orange
                _ => Color.white,
            };
            float scale = type == 1 ? 1.6f : 1f;
            explosionScale = type == 1 ? 2f : 1f;

            if (pickup) {
                // Floating, blinking a bit so it reads as "something to grab"
                float t = Time.time * 3f;
                tint = Color.Lerp(tint, Color.white, (Mathf.Sin(t * 2f) + 1f) * 0.25f);
                spriteTransform.localPosition = new Vector3(0, Mathf.Sin(t) * 0.06f + 0.06f, spriteTransform.localPosition.z);
                scale *= 1f + Mathf.Sin(t * 2f) * 0.05f;
            } else {
                spriteTransform.localPosition = new Vector3(0, 0, spriteTransform.localPosition.z);
                if (lit && bobomb->CurrentDetonationFrames < 60) {
                    // Last second: swelling, faster and faster
                    float p = 1f - bobomb->CurrentDetonationFrames / 60f;
                    scale *= 1f + p * 0.2f + Mathf.Sin(Time.time * (10f + p * 30f)) * 0.04f * p;
                }
            }
            sRenderer.color = tint;
            spriteTransform.localScale = baseScale * scale;
        }

        private void OnGameEnded(EventGameEnded e) {
            sfx.Stop();
        }

        private void OnPlayComboSound(EventPlayComboSound e) {
            if (e.Entity != EntityRef) {
                return;
            }

            sfx.PlayOneShot(QuantumViewUtils.GetComboSoundEffect(e.Combo));
        }

        private void OnBobombExploded(EventBobombExploded e) {
            if (e.Entity != EntityRef) {
                return;
            }

            GameObject explosion = Instantiate(explosionPrefab, sRenderer.bounds.center, Quaternion.identity);
            NSMB.Entities.Player.SmashVfx.ScaleParticles(explosion, explosionScale); // Bomb Smash Mega bomb: bigger explosion
            sfx.Stop();
        }

        private void OnBobombLit(EventBobombLit e) {
            if (e.Entity != EntityRef) {
                return;
            }

            sfx.Play(SoundEffect.Enemy_Bobomb_Fuse);
        }

        private void OnGameResynced(CallbackGameResynced e) {
            sfx.Stop();
        }
    }
}

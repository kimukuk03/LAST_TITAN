using CowMeat.Combat;
using UnityEngine;

namespace CowMeat.Player
{
    /// <summary>
    /// Orbit third-person camera for the robot. Put on Main Camera and set <see cref="target"/> (robot root).
    /// Mouse rotates yaw/pitch while the cursor is locked; Esc unlocks, left click relocks (that click is not an attack).
    /// Pulls in when world geometry is between the pivot and the camera. Screen center = aim direction.
    /// Runs Update early so the controller reads this frame's yaw.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    [RequireComponent(typeof(Camera))]
    public class ThirdPersonCamera : MonoBehaviour
    {
        public static ThirdPersonCamera Instance { get; private set; }

        public Transform target;

        [Header("Framing")]
        public float distance = 110f;
        [Tooltip("Orbit pivot height above the robot's feet (robot is ~50 m tall).")]
        public float pivotHeight = 50f;
        public float shoulderOffset = 0f;
        public float defaultPitch = 12f;
        public float minPitch = -35f;
        public float maxPitch = 65f;
        public float farClip = 3000f;

        [Header("Input")]
        public float mouseSensitivity = 2.5f;
        public bool invertY = false;

        [Header("Smoothing")]
        public float followSharpness = 25f;
        public float pullInSharpness = 30f;
        public float pullOutSharpness = 4f;

        [Header("Collision")]
        public float collisionRadius = 3f;
        public float minDistance = 8f;

        private Camera cam;
        private float yaw, pitch;
        private float currentDistance;
        private Vector3 smoothedPivot;
        private bool initialized;
        private int relockFrame = -1;
        private bool wasMissileAim;

        private float shakeAmplitude, shakeDuration, shakeTimer;

        public Camera Cam => cam ? cam : (cam = GetComponent<Camera>());
        public float Yaw => yaw;
        public float Pitch => pitch;
        public Quaternion YawRotation => Quaternion.Euler(0f, yaw, 0f);

        /// <summary>True when gameplay mouse input (attacks) should be read this frame.</summary>
        public bool InputActive => Cursor.lockState == CursorLockMode.Locked && Time.frameCount != relockFrame;

        /// <summary>Gameplay input gate usable without a camera instance (true if no camera).</summary>
        public static bool GameplayInputActive => !Instance || Instance.InputActive;
        /// <summary>Optional scene tool (attack lab UI mode): while it returns true the cursor stays free for on-screen buttons.</summary>
        public static System.Func<bool> ExternalCursorFree;

        /// <summary>Adds camera shake (amplitude in meters). Stronger shake replaces weaker.</summary>
        public static void Shake(float amplitude, float duration)
        {
            // Hard cap: many effects can request shakes at once; the view must stay readable.
            if (Instance) Instance.AddShake(Mathf.Min(amplitude, Instance.maxShake), Mathf.Min(duration, 0.6f));
        }

        [Tooltip("Upper limit of any camera shake amplitude (m).")]
        public float maxShake = 2.5f;

        // ---- Revision14: brief attention on a point (kaiju phase-2 roar). The player's yaw / pitch are never changed:
        // only the final view is bent toward the point and the FOV narrows a little, then both ease back.
        private Transform attentionTarget;
        private float attentionStart = -99f, attentionDuration, attentionFov, baseFov = -1f;
        [Tooltip("Attention: how far the view turns toward the subject (0..1) and the FOV narrowing (deg).")]
        public float attentionWeight = 0.6f, attentionFovKick = 7f;

        /// <summary>Turns the view toward <paramref name="subject"/> for a moment (eases in / out), FOV punched in.</summary>
        public static void Attention(Transform subject, float duration)
        {
            if (!Instance || !subject) return;
            var c = Instance;
            c.attentionTarget = subject;
            c.attentionStart = Time.unscaledTime;
            c.attentionDuration = Mathf.Max(0.3f, duration);
            if (c.baseFov < 0f) c.baseFov = c.Cam.fieldOfView;
        }

        public void AddShake(float amplitude, float duration)
        {
            float remaining = shakeDuration > 0f ? shakeAmplitude * (shakeTimer / shakeDuration) : 0f;
            if (amplitude < remaining) return;
            shakeAmplitude = amplitude;
            shakeDuration = shakeTimer = Mathf.Max(0.01f, duration);
        }

        private void Awake()
        {
            cam = GetComponent<Camera>();
            cam.farClipPlane = Mathf.Max(cam.farClipPlane, farClip);
        }

        private void OnEnable()
        {
            Instance = this;
            LockCursor(true);
        }

        private void OnDisable()
        {
            if (Instance == this) Instance = null;
        }

        private void Start()
        {
            if (!target && PlayerRobotController.Instance) target = PlayerRobotController.Instance.transform;
            SnapToTarget();
        }

        /// <summary>Place the camera directly behind the target (also works in Edit mode).</summary>
        public void SnapToTarget()
        {
            if (!target) return;
            yaw = target.eulerAngles.y;
            pitch = defaultPitch;
            currentDistance = distance;
            smoothedPivot = PivotTarget();
            initialized = true;
            ApplyTransform(0f);
        }

        private void Update()
        {
            // Menus (title / countdown / pause / result) own the cursor; Esc opens the pause menu (CombatGameManager).
            bool missileAim = PlayerRobotController.MissileAiming;
            if (CombatGameManager.CursorFree || missileAim || (ExternalCursorFree != null && ExternalCursorFree()))
            {
                // Menus own the cursor; missile aim frees it to pick a weak-point marker (camera holds still).
                if (Cursor.lockState != CursorLockMode.None) LockCursor(false);
                if (missileAim) wasMissileAim = true;
            }
            else if (wasMissileAim)
            {
                wasMissileAim = false;
                LockCursor(true); // aim released: back to normal mouse look (no click needed)
                relockFrame = Time.frameCount;
            }
            else if (Input.GetKeyDown(KeyCode.Escape)) LockCursor(false);
            else if (Cursor.lockState != CursorLockMode.Locked && Input.GetMouseButtonDown(0))
            {
                LockCursor(true);
                relockFrame = Time.frameCount;
            }

            if (Cursor.lockState == CursorLockMode.Locked)
            {
                yaw += Input.GetAxis("Mouse X") * mouseSensitivity;
                pitch += Input.GetAxis("Mouse Y") * mouseSensitivity * (invertY ? 1f : -1f);
                pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
                yaw = Mathf.Repeat(yaw, 360f);
            }
        }

        private void LateUpdate()
        {
            if (!target)
            {
                if (PlayerRobotController.Instance) target = PlayerRobotController.Instance.transform;
                if (!target) return;
            }
            if (!initialized) SnapToTarget();

            float dt = Time.deltaTime;
            smoothedPivot = Vector3.Lerp(smoothedPivot, PivotTarget(), 1f - Mathf.Exp(-followSharpness * dt));
            ApplyTransform(dt);
        }

        private Vector3 PivotTarget()
        {
            return target.position + Vector3.up * pivotHeight + YawRotation * Vector3.right * shoulderOffset;
        }

        private void ApplyTransform(float dt)
        {
            var rot = Quaternion.Euler(pitch, yaw, 0f);
            var back = rot * Vector3.back;

            float wanted = distance;
            // City + kaiju body: the camera never ends up inside a building or the kaiju (the robot itself is excluded).
            if (Physics.SphereCast(smoothedPivot, collisionRadius, back, out var hit, distance, CombatLayers.WorldMask | CombatLayers.KaijuMask,
                    QueryTriggerInteraction.Ignore))
                wanted = Mathf.Max(minDistance, hit.distance - 1f);

            if (dt <= 0f) currentDistance = wanted;
            else
            {
                float sharp = wanted < currentDistance ? pullInSharpness : pullOutSharpness;
                currentDistance = Mathf.Lerp(currentDistance, wanted, 1f - Mathf.Exp(-sharp * dt));
                if (wanted < currentDistance - 15f) currentDistance = wanted + 15f; // never lag far inside a wall
            }

            var pos = smoothedPivot + back * currentDistance;

            if (shakeTimer > 0f && dt > 0f)
            {
                shakeTimer -= dt;
                float k = shakeAmplitude * Mathf.Clamp01(shakeTimer / shakeDuration);
                float tt = Time.time * 35f;
                pos += rot * new Vector3(Mathf.PerlinNoise(tt, 0.3f) - 0.5f, Mathf.PerlinNoise(0.7f, tt) - 0.5f, 0f) * (2f * k);
            }

            float at = Time.unscaledTime - attentionStart;
            if (attentionTarget && at < attentionDuration)
            {
                // ease in over the first 25 %, hold, ease out over the last 35 %
                float u = at / attentionDuration;
                float w = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(u / 0.25f)) * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((1f - u) / 0.35f));
                var look = Quaternion.LookRotation(attentionTarget.position + Vector3.up * 38f - pos);
                rot = Quaternion.Slerp(rot, look, w * attentionWeight);
                if (baseFov > 0f) Cam.fieldOfView = baseFov - attentionFovKick * w;
            }
            else if (baseFov > 0f)
            {
                Cam.fieldOfView = baseFov;
                baseFov = -1f;
                attentionTarget = null;
            }
            transform.SetPositionAndRotation(pos, rot);
        }

        private static void LockCursor(bool locked)
        {
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }
    }
}

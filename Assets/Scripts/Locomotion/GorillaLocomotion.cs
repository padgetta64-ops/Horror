using System;
using UnityEngine;

/// <summary>
/// Rigidbody-based, thumbstick-free hand locomotion for an XR Origin.
/// The tracked hand anchors drive trigger-sphere probes. When a probe contacts a
/// locomotion surface, controller motion is converted into player velocity.
///
/// Unity 6 API: this script intentionally uses Rigidbody.linearVelocity.
/// </summary>
[DisallowMultipleComponent]
[RequireComponent(typeof(Rigidbody), typeof(CapsuleCollider))]
public sealed class GorillaLocomotion : MonoBehaviour
{
    public enum SurfaceKind
    {
        Unknown,
        Metal,
        Concrete,
        Wood
    }

    /// <summary>
    /// Local impact data that a later Fusion adapter can relay to other players.
    /// This phase only plays the sound locally; it does not depend on Photon.
    /// </summary>
    public struct SurfaceImpactInfo
    {
        public readonly bool IsLeftHand;
        public readonly SurfaceKind Surface;
        public readonly Vector3 Point;
        public readonly float Speed;

        public SurfaceImpactInfo(bool isLeftHand, SurfaceKind surface, Vector3 point, float speed)
        {
            IsLeftHand = isLeftHand;
            Surface = surface;
            Point = point;
            Speed = speed;
        }
    }

    /// <summary>
    /// Raised when a hand makes a fast enough surface impact. Phase 2 can
    /// subscribe and forward this event through Fusion without changing this script.
    /// </summary>
    public event Action<SurfaceImpactInfo> SurfaceImpactDetected;

    [Header("XR rig and player body")]
    [SerializeField] private Rigidbody playerBody;
    [SerializeField] private CapsuleCollider playerCapsule;
    [SerializeField] private Transform leftHandAnchor;
    [SerializeField] private Transform rightHandAnchor;

    [Header("Hand probe spheres")]
    [Tooltip("Trigger SphereCollider child of the player Rigidbody, on the HandProbe layer.")]
    [SerializeField] private SphereCollider leftHandProbe;
    [Tooltip("Trigger SphereCollider child of the player Rigidbody, on the HandProbe layer.")]
    [SerializeField] private SphereCollider rightHandProbe;
    [Tooltip("Only colliders on this layer can push the player. Set this to LocomotionSurface.")]
    [SerializeField] private LayerMask locomotionSurfaceMask;
    [SerializeField, Min(0.001f)] private float contactSkin = 0.008f;
    [Tooltip("Tracking-origin jumps larger than this are ignored for one physics step.")]
    [SerializeField, Min(0.05f)] private float maxHandTrackingDelta = 0.65f;

    [Header("Movement tuning")]
    [Tooltip("Maximum hand-driven correction applied per physics step, in metres.")]
    [SerializeField, Min(0.01f)] private float maxCorrectionPerStep = 0.24f;
    [SerializeField, Min(0.1f)] private float maxPlayerSpeed = 8.0f;

    [Header("Local surface slap audio")]
    [SerializeField] private AudioSource leftHandAudioSource;
    [SerializeField] private AudioSource rightHandAudioSource;
    [SerializeField] private AudioClip[] metalSlapClips;
    [SerializeField] private AudioClip[] concreteSlapClips;
    [SerializeField] private AudioClip[] woodSlapClips;
    [SerializeField] private AudioClip[] defaultSlapClips;
    [SerializeField, Range(0f, 1f)] private float slapVolume = 0.8f;
    [SerializeField, Min(0f)] private float minimumSlapSpeed = 1.15f;
    [SerializeField, Min(0f)] private float slapCooldown = 0.2f;

    private const int OverlapBufferSize = 24;
    private readonly Collider[] overlapBuffer = new Collider[OverlapBufferSize];

    private HandState leftState;
    private HandState rightState;

    private struct HandState
    {
        public bool Initialized;
        public bool WasTouching;
        public Vector3 PreviousLocalCenter;
        public float NextAllowedSlapTime;
    }

    private struct HandContact
    {
        public bool IsTouching;
        public Collider Surface;
        public Vector3 Correction;
        public Vector3 Point;
        public float HandSpeed;
    }

    private void Awake()
    {
        if (playerBody == null)
        {
            playerBody = GetComponent<Rigidbody>();
        }

        if (playerCapsule == null)
        {
            playerCapsule = GetComponent<CapsuleCollider>();
        }

        if (playerBody == null || playerCapsule == null)
        {
            Debug.LogError("GorillaLocomotion requires a Rigidbody and CapsuleCollider on the XR Origin root.", this);
            enabled = false;
            return;
        }

        if (playerBody.isKinematic)
        {
            Debug.LogError("GorillaLocomotion needs a non-kinematic Rigidbody. Disable Is Kinematic on the XR Origin.", this);
            enabled = false;
            return;
        }

        if (leftHandAnchor == null || rightHandAnchor == null ||
            leftHandProbe == null || rightHandProbe == null)
        {
            Debug.LogError("Assign both tracked hand anchors and both hand-probe SphereColliders in the Inspector.", this);
            enabled = false;
            return;
        }

        PrepareProbe(leftHandProbe);
        PrepareProbe(rightHandProbe);

        // A non-rotating player capsule is much more stable in VR. Physical yaw
        // turning remains available because the headset/controller rig can turn inside it.
        playerBody.constraints |= RigidbodyConstraints.FreezeRotation;

        if (locomotionSurfaceMask.value == 0)
        {
            int surfaceLayer = LayerMask.NameToLayer("LocomotionSurface");
            if (surfaceLayer >= 0)
            {
                locomotionSurfaceMask = 1 << surfaceLayer;
            }
            else
            {
                Debug.LogError("Create the 'LocomotionSurface' layer and assign it to Locomotion Surface Mask.", this);
            }
        }
    }

    private void FixedUpdate()
    {
        if (playerBody == null || leftHandAnchor == null || rightHandAnchor == null)
        {
            return;
        }

        float deltaTime = Time.fixedDeltaTime;
        Vector3 leftCenter = SetProbePoseAndGetCenter(leftHandProbe, leftHandAnchor);
        Vector3 rightCenter = SetProbePoseAndGetCenter(rightHandProbe, rightHandAnchor);

        HandContact leftContact = SolveHand(leftHandProbe, leftCenter, ref leftState, deltaTime);
        HandContact rightContact = SolveHand(rightHandProbe, rightCenter, ref rightState, deltaTime);

        Vector3 correction = Vector3.zero;
        int touchingHands = 0;

        if (leftContact.IsTouching)
        {
            correction += leftContact.Correction;
            touchingHands++;
        }

        if (rightContact.IsTouching)
        {
            correction += rightContact.Correction;
            touchingHands++;
        }

        // Two planted hands should not double the movement speed when both are
        // pushing the same surface. Opposing corrections naturally cancel out.
        if (touchingHands > 1)
        {
            correction /= touchingHands;
        }

        correction = Vector3.ClampMagnitude(correction, maxCorrectionPerStep);
        ApplyHandCorrection(correction, deltaTime);

        TryPlaySlap(leftContact, true, ref leftState);
        TryPlaySlap(rightContact, false, ref rightState);

        SaveHandState(leftCenter, leftContact.IsTouching, ref leftState);
        SaveHandState(rightCenter, rightContact.IsTouching, ref rightState);
    }

    private void PrepareProbe(SphereCollider probe)
    {
        if (probe == null)
        {
            return;
        }

        // Probes are query/trigger volumes, never solid colliders that can snag
        // the player capsule. The player is moved by the hand-contact solver below.
        probe.isTrigger = true;
    }

    private Vector3 SetProbePoseAndGetCenter(SphereCollider probe, Transform handAnchor)
    {
        probe.transform.SetPositionAndRotation(handAnchor.position, handAnchor.rotation);
        return probe.transform.TransformPoint(probe.center);
    }

    private HandContact SolveHand(SphereCollider probe, Vector3 currentCenter, ref HandState state, float deltaTime)
    {
        HandContact result = new HandContact();
        Vector3 currentLocalCenter = transform.InverseTransformPoint(currentCenter);

        if (!state.Initialized)
        {
            state.PreviousLocalCenter = currentLocalCenter;
            state.Initialized = true;
            state.WasTouching = false;
            return result;
        }

        // Use body-local hand positions. Moving the Rigidbody then does not look
        // like extra controller motion on the next physics tick.
        Vector3 previousCenter = transform.TransformPoint(state.PreviousLocalCenter);
        Vector3 handDelta = currentCenter - previousCenter;
        float handDistance = handDelta.magnitude;

        if (handDistance > maxHandTrackingDelta)
        {
            // OpenXR recentering / tracking recovery should not launch the player.
            state.PreviousLocalCenter = currentLocalCenter;
            state.WasTouching = false;
            return result;
        }

        result.HandSpeed = deltaTime > 0f ? handDistance / deltaTime : 0f;

        float probeRadius = GetWorldRadius(probe);
        int overlapCount = Physics.OverlapSphereNonAlloc(
            currentCenter,
            probeRadius + contactSkin,
            overlapBuffer,
            locomotionSurfaceMask,
            QueryTriggerInteraction.Ignore);

        Collider penetratingSurface = null;
        Vector3 separationDirection = Vector3.zero;
        float penetrationDepth = 0f;
        Collider nearbyPreviouslyTouchedSurface = null;
        Vector3 nearbyPoint = currentCenter;
        float nearestGap = float.PositiveInfinity;

        for (int i = 0; i < overlapCount; i++)
        {
            Collider candidate = overlapBuffer[i];
            if (!IsUsableSurface(candidate))
            {
                continue;
            }

            bool penetrates = Physics.ComputePenetration(
                probe,
                probe.transform.position,
                probe.transform.rotation,
                candidate,
                candidate.transform.position,
                candidate.transform.rotation,
                out Vector3 direction,
                out float distance);

            if (penetrates && distance > penetrationDepth)
            {
                penetratingSurface = candidate;
                separationDirection = direction;
                penetrationDepth = distance;
            }
            else if (state.WasTouching)
            {
                // Keep a planted hand engaged while it slides along a surface.
                // If it moves away far enough, the proximity check releases it.
                Vector3 closestPoint = candidate.ClosestPoint(currentCenter);
                float gap = Vector3.Distance(currentCenter, closestPoint);
                if (gap <= probeRadius + contactSkin && gap < nearestGap)
                {
                    nearbyPreviouslyTouchedSurface = candidate;
                    nearbyPoint = closestPoint;
                    nearestGap = gap;
                }
            }
        }

        if (penetratingSurface != null)
        {
            result.IsTouching = true;
            result.Surface = penetratingSurface;
            result.Point = penetratingSurface.ClosestPoint(currentCenter);

            // Counter the controller's movement while the hand is planted, then
            // add the minimum separation needed to keep the sphere out of geometry.
            // Moving the hand outward releases it instead of pulling the player back in.
            float outwardMotion = Vector3.Dot(handDelta, separationDirection);
            if (outwardMotion > 0f)
            {
                result.Correction = separationDirection * penetrationDepth;
            }
            else
            {
                result.Correction = -handDelta + separationDirection * penetrationDepth;
            }

            return result;
        }

        if (nearbyPreviouslyTouchedSurface != null)
        {
            Vector3 normal = currentCenter - nearbyPoint;
            if (normal.sqrMagnitude > 0.000001f)
            {
                normal.Normalize();
                float outwardMotion = Vector3.Dot(handDelta, normal);
                float currentGap = Vector3.Distance(currentCenter, nearbyPoint);

                if (outwardMotion <= 0f || currentGap < probeRadius - contactSkin)
                {
                    result.IsTouching = true;
                    result.Surface = nearbyPreviouslyTouchedSurface;
                    result.Point = nearbyPoint;
                    result.Correction = -handDelta;
                    return result;
                }
            }
        }

        if (handDistance > 0.0001f)
        {
            Vector3 direction = handDelta / handDistance;
            if (Physics.SphereCast(
                previousCenter,
                probeRadius,
                direction,
                out RaycastHit hit,
                handDistance,
                locomotionSurfaceMask,
                QueryTriggerInteraction.Ignore) &&
                IsUsableSurface(hit.collider) &&
                Vector3.Dot(handDelta, hit.normal) < 0f)
            {
                Vector3 remainingMotionAfterContact = currentCenter - (previousCenter + direction * hit.distance);
                result.IsTouching = true;
                result.Surface = hit.collider;
                result.Point = hit.point;
                result.Correction = -remainingMotionAfterContact;
            }
        }

        return result;
    }

    private bool IsUsableSurface(Collider candidate)
    {
        return candidate != null &&
               candidate.enabled &&
               candidate.gameObject.activeInHierarchy &&
               !candidate.isTrigger &&
               candidate.attachedRigidbody != playerBody;
    }

    private static float GetWorldRadius(SphereCollider probe)
    {
        Vector3 scale = probe.transform.lossyScale;
        float largestScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        return probe.radius * largestScale;
    }

    private void ApplyHandCorrection(Vector3 correction, float deltaTime)
    {
        if (correction.sqrMagnitude < 0.0000001f || deltaTime <= 0f)
        {
            return;
        }

        Vector3 pushDirection = correction.normalized;
        float requestedSpeed = correction.magnitude / deltaTime;
        Vector3 velocity = playerBody.linearVelocity;
        float currentSpeedAlongPush = Vector3.Dot(velocity, pushDirection);

        // Set the component needed to match the hand's push without erasing
        // existing momentum in other directions (the release becomes a swing).
        float velocityChange = requestedSpeed - currentSpeedAlongPush;
        if (velocityChange > 0f)
        {
            velocity += pushDirection * velocityChange;
        }

        playerBody.linearVelocity = Vector3.ClampMagnitude(velocity, maxPlayerSpeed);
    }

    private void TryPlaySlap(HandContact contact, bool isLeftHand, ref HandState state)
    {
        if (!contact.IsTouching || contact.Surface == null || contact.HandSpeed < minimumSlapSpeed)
        {
            return;
        }

        float now = Time.unscaledTime;
        if (now < state.NextAllowedSlapTime)
        {
            return;
        }

        SurfaceKind surfaceKind = GetSurfaceKind(contact.Surface);
        SurfaceImpactDetected?.Invoke(new SurfaceImpactInfo(isLeftHand, surfaceKind, contact.Point, contact.HandSpeed));

        AudioSource source = isLeftHand ? leftHandAudioSource : rightHandAudioSource;
        AudioClip[] clips = GetClips(surfaceKind);
        if (source != null && clips != null && clips.Length > 0)
        {
            AudioClip clip = clips[UnityEngine.Random.Range(0, clips.Length)];
            if (clip != null)
            {
                source.PlayOneShot(clip, slapVolume);
            }
        }

        state.NextAllowedSlapTime = now + slapCooldown;
    }

    private static SurfaceKind GetSurfaceKind(Collider surface)
    {
        string tag = surface.gameObject.tag;
        if (tag == "SurfaceMetal")
        {
            return SurfaceKind.Metal;
        }

        if (tag == "SurfaceConcrete")
        {
            return SurfaceKind.Concrete;
        }

        if (tag == "SurfaceWood")
        {
            return SurfaceKind.Wood;
        }

        return SurfaceKind.Unknown;
    }

    private AudioClip[] GetClips(SurfaceKind kind)
    {
        switch (kind)
        {
            case SurfaceKind.Metal:
                return metalSlapClips;
            case SurfaceKind.Concrete:
                return concreteSlapClips;
            case SurfaceKind.Wood:
                return woodSlapClips;
            default:
                return defaultSlapClips;
        }
    }

    private void SaveHandState(Vector3 worldCenter, bool isTouching, ref HandState state)
    {
        state.PreviousLocalCenter = transform.InverseTransformPoint(worldCenter);
        state.WasTouching = isTouching;
        state.Initialized = true;
    }

    private void OnValidate()
    {
        contactSkin = Mathf.Max(0.001f, contactSkin);
        maxHandTrackingDelta = Mathf.Max(0.05f, maxHandTrackingDelta);
        maxCorrectionPerStep = Mathf.Max(0.01f, maxCorrectionPerStep);
        maxPlayerSpeed = Mathf.Max(0.1f, maxPlayerSpeed);
        minimumSlapSpeed = Mathf.Max(0f, minimumSlapSpeed);
        slapCooldown = Mathf.Max(0f, slapCooldown);
    }

    private void OnDrawGizmosSelected()
    {
        DrawProbeGizmo(leftHandProbe);
        DrawProbeGizmo(rightHandProbe);
    }

    private static void DrawProbeGizmo(SphereCollider probe)
    {
        if (probe == null)
        {
            return;
        }

        Gizmos.color = new Color(0.25f, 0.85f, 1f, 0.9f);
        Gizmos.DrawWireSphere(probe.transform.TransformPoint(probe.center), GetWorldRadius(probe));
    }
}

using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// Camera-locked world-space loading overlay for XR. The XR rig that owns this
/// component is kept alive while single-mode scenes load, so the headset never
/// loses its camera or briefly renders an empty scene.
/// </summary>
[DisallowMultipleComponent]
public sealed class VRLoadingScreen : MonoBehaviour
{
    public static VRLoadingScreen Instance { get; private set; }

    [Header("Bootstrap scene")]
    [SerializeField] private string bootstrapSceneName = "00_Loading";
    [SerializeField] private string startupSceneName = "01_Hub";
    [SerializeField] private bool autoLoadStartupScene = true;

    [Header("XR camera")]
    [Tooltip("Assign the Main Camera on the persistent XR Origin. If empty, this component searches its children.")]
    [SerializeField] private Camera xrCamera;

    [Header("Transition timing")]
    [SerializeField, Min(0f)] private float fadeDuration = 0.35f;
    [SerializeField, Min(0f)] private float postLoadHoldSeconds = 0.15f;
    [SerializeField, Min(1f)] private float spinnerDegreesPerSecond = 220f;

    private GameObject overlayRoot;
    private Canvas overlayCanvas;
    private CanvasGroup overlayGroup;
    private Text statusLabel;
    private RectTransform spinnerTransform;
    private bool transitionInProgress;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Debug.LogWarning("A second VRLoadingScreen was found. Destroying the duplicate.", this);
            Destroy(gameObject);
            enabled = false;
            return;
        }

        Instance = this;

        // This component is intended to live on the XR Origin root. Persisting
        // the root also preserves the tracked camera and XR Interaction Manager.
        DontDestroyOnLoad(transform.root.gameObject);

        EnsureOverlay();
        if (overlayGroup != null && SceneManager.GetActiveScene().name == bootstrapSceneName)
        {
            overlayGroup.alpha = 1f;
            SetStatus("Starting headset...");
        }
    }

    private void Start()
    {
        EnsureOverlay();

        if (autoLoadStartupScene &&
            !string.IsNullOrWhiteSpace(startupSceneName) &&
            SceneManager.GetActiveScene().name == bootstrapSceneName)
        {
            LoadSceneAsync(startupSceneName, "Loading hub...");
        }
    }

    private void LateUpdate()
    {
        if (overlayRoot == null)
        {
            EnsureOverlay();
        }

        if (spinnerTransform != null && overlayGroup != null && overlayGroup.alpha > 0.001f)
        {
            spinnerTransform.Rotate(0f, 0f, -spinnerDegreesPerSecond * Time.unscaledDeltaTime, Space.Self);
        }
    }

    /// <summary>
    /// Fades to black, loads a scene asynchronously in Single mode, then fades
    /// back in. The scene must be listed in the active Build Profile/Build Settings.
    /// </summary>
    public Coroutine LoadSceneAsync(string sceneName, string loadingMessage = null)
    {
        if (transitionInProgress)
        {
            Debug.LogWarning("A scene transition is already running; ignoring the additional request.", this);
            return null;
        }

        return StartCoroutine(LoadSceneRoutine(sceneName, loadingMessage));
    }

    /// <summary>Use from a Photon room-transition coroutine to cover the headset.</summary>
    public IEnumerator ShowAndWait(string message)
    {
        EnsureOverlay();
        if (overlayGroup == null)
        {
            Debug.LogError("The loading overlay could not find an XR camera. Assign the XR Camera field.", this);
            yield break;
        }

        SetStatus(message);
        yield return FadeTo(1f, fadeDuration);
    }

    /// <summary>Use after a Photon room transition has completed successfully.</summary>
    public IEnumerator HideAndWait()
    {
        if (overlayGroup == null)
        {
            yield break;
        }

        yield return FadeTo(0f, fadeDuration);
    }

    /// <summary>Update the status while the overlay is visible, for example during Photon connect/join.</summary>
    public void SetStatus(string message)
    {
        if (statusLabel != null)
        {
            statusLabel.text = string.IsNullOrWhiteSpace(message) ? "Please wait..." : message;
        }
    }

    private IEnumerator LoadSceneRoutine(string sceneName, string loadingMessage)
    {
        transitionInProgress = true;
        EnsureOverlay();

        if (string.IsNullOrWhiteSpace(sceneName))
        {
            Debug.LogError("VRLoadingScreen received an empty scene name.", this);
            transitionInProgress = false;
            yield break;
        }

        if (!Application.CanStreamedLevelBeLoaded(sceneName))
        {
            Debug.LogError(
                "Scene '" + sceneName + "' is not in the active Build Profile/Build Settings scene list.",
                this);
            SetStatus("Scene is not in the build list: " + sceneName);
            if (overlayGroup != null)
            {
                yield return FadeTo(0f, fadeDuration);
            }

            transitionInProgress = false;
            yield break;
        }

        if (overlayGroup == null)
        {
            Debug.LogError("VRLoadingScreen could not create its overlay. Assign the XR Camera field.", this);
            transitionInProgress = false;
            yield break;
        }

        string message = string.IsNullOrWhiteSpace(loadingMessage)
            ? "Loading " + sceneName + "..."
            : loadingMessage;

        SetStatus(message);
        yield return FadeTo(1f, fadeDuration);
        yield return new WaitForEndOfFrame();

        AsyncOperation operation = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Single);
        if (operation == null)
        {
            Debug.LogError("Unity could not start loading scene '" + sceneName + "'.", this);
            SetStatus("Could not load " + sceneName);
            yield return FadeTo(0f, fadeDuration);
            transitionInProgress = false;
            yield break;
        }

        while (!operation.isDone)
        {
            // Unity reports load progress up to 0.9 before scene activation.
            int percent = Mathf.RoundToInt(Mathf.Clamp01(operation.progress / 0.9f) * 100f);
            SetStatus(message + " " + percent + "%");
            yield return null;
        }

        SetStatus(message);
        if (postLoadHoldSeconds > 0f)
        {
            yield return new WaitForSecondsRealtime(postLoadHoldSeconds);
        }

        yield return FadeTo(0f, fadeDuration);
        transitionInProgress = false;
    }

    private IEnumerator FadeTo(float targetAlpha, float duration)
    {
        if (overlayGroup == null)
        {
            yield break;
        }

        if (overlayRoot != null && !overlayRoot.activeSelf)
        {
            overlayRoot.SetActive(true);
        }

        float startAlpha = overlayGroup.alpha;
        if (duration <= 0f)
        {
            overlayGroup.alpha = targetAlpha;
            yield break;
        }

        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(elapsed / duration);
            t = t * t * (3f - 2f * t); // Smoothstep; no scaled-time dependency.
            overlayGroup.alpha = Mathf.Lerp(startAlpha, targetAlpha, t);
            yield return null;
        }

        overlayGroup.alpha = targetAlpha;
    }

    private void EnsureOverlay()
    {
        Camera cameraToUse = ResolveXrCamera();
        if (cameraToUse == null)
        {
            return;
        }

        if (overlayRoot != null)
        {
            if (overlayRoot.transform.parent != cameraToUse.transform)
            {
                overlayRoot.transform.SetParent(cameraToUse.transform, false);
                overlayRoot.transform.localPosition = new Vector3(0f, 0f, 1f);
                overlayRoot.transform.localRotation = Quaternion.identity;
            }

            if (overlayCanvas != null)
            {
                overlayCanvas.worldCamera = cameraToUse;
            }

            return;
        }

        overlayRoot = new GameObject(
            "VR Loading Overlay",
            typeof(RectTransform),
            typeof(Canvas),
            typeof(CanvasScaler),
            typeof(CanvasGroup));

        RectTransform rootRect = overlayRoot.GetComponent<RectTransform>();
        rootRect.SetParent(cameraToUse.transform, false);
        rootRect.localPosition = new Vector3(0f, 0f, 1f);
        rootRect.localRotation = Quaternion.identity;
        rootRect.localScale = Vector3.one * 0.001f;
        rootRect.sizeDelta = new Vector2(5000f, 5000f);

        overlayCanvas = overlayRoot.GetComponent<Canvas>();
        overlayCanvas.renderMode = RenderMode.WorldSpace;
        overlayCanvas.worldCamera = cameraToUse;
        overlayCanvas.overrideSorting = true;
        overlayCanvas.sortingOrder = 30000;

        CanvasScaler scaler = overlayRoot.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
        scaler.scaleFactor = 1f;
        scaler.referencePixelsPerUnit = 100f;

        overlayGroup = overlayRoot.GetComponent<CanvasGroup>();
        overlayGroup.alpha = 0f;
        overlayGroup.interactable = false;
        overlayGroup.blocksRaycasts = false;

        RectTransform backgroundRect = CreateRectChild(rootRect, "Black Fade");
        StretchToParent(backgroundRect);
        Image background = backgroundRect.gameObject.AddComponent<Image>();
        background.color = Color.black;
        background.raycastTarget = false;

        RectTransform spinnerRect = CreateRectChild(rootRect, "Progress Spinner");
        spinnerRect.anchorMin = new Vector2(0.5f, 0.5f);
        spinnerRect.anchorMax = new Vector2(0.5f, 0.5f);
        spinnerRect.pivot = new Vector2(0.5f, 0.5f);
        spinnerRect.anchoredPosition = new Vector2(0f, 95f);
        spinnerRect.sizeDelta = new Vector2(120f, 120f);
        spinnerTransform = spinnerRect;
        CreateSpinnerDots(spinnerRect);

        RectTransform statusRect = CreateRectChild(rootRect, "Status Text");
        statusRect.anchorMin = new Vector2(0.5f, 0.5f);
        statusRect.anchorMax = new Vector2(0.5f, 0.5f);
        statusRect.pivot = new Vector2(0.5f, 0.5f);
        statusRect.anchoredPosition = new Vector2(0f, -85f);
        statusRect.sizeDelta = new Vector2(2600f, 170f);

        statusLabel = statusRect.gameObject.AddComponent<Text>();
        statusLabel.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        statusLabel.fontSize = 70;
        statusLabel.alignment = TextAnchor.MiddleCenter;
        statusLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
        statusLabel.verticalOverflow = VerticalWrapMode.Overflow;
        statusLabel.color = new Color(0.82f, 0.85f, 0.9f, 1f);
        statusLabel.raycastTarget = false;
        statusLabel.text = "Please wait...";
    }

    private void CreateSpinnerDots(RectTransform spinnerRoot)
    {
        const int dotCount = 10;
        const float radius = 43f;

        for (int i = 0; i < dotCount; i++)
        {
            float angle = (Mathf.PI * 2f * i) / dotCount;
            RectTransform dotRect = CreateRectChild(spinnerRoot, "Dot " + i);
            dotRect.anchorMin = new Vector2(0.5f, 0.5f);
            dotRect.anchorMax = new Vector2(0.5f, 0.5f);
            dotRect.pivot = new Vector2(0.5f, 0.5f);
            dotRect.anchoredPosition = new Vector2(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
            dotRect.sizeDelta = new Vector2(10f, 20f);
            dotRect.localRotation = Quaternion.Euler(0f, 0f, -angle * Mathf.Rad2Deg);

            Image dotImage = dotRect.gameObject.AddComponent<Image>();
            float alpha = Mathf.Lerp(0.18f, 0.9f, 1f - (float)i / dotCount);
            dotImage.color = new Color(0.78f, 0.83f, 0.9f, alpha);
            dotImage.raycastTarget = false;
        }
    }

    private static RectTransform CreateRectChild(RectTransform parent, string objectName)
    {
        GameObject child = new GameObject(objectName, typeof(RectTransform));
        RectTransform rect = child.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        return rect;
    }

    private static void StretchToParent(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        rect.pivot = new Vector2(0.5f, 0.5f);
    }

    private Camera ResolveXrCamera()
    {
        if (xrCamera != null)
        {
            return xrCamera;
        }

        Camera[] childCameras = GetComponentsInChildren<Camera>(true);
        for (int i = 0; i < childCameras.Length; i++)
        {
            if (childCameras[i] != null && childCameras[i].CompareTag("MainCamera"))
            {
                xrCamera = childCameras[i];
                return xrCamera;
            }
        }

        if (childCameras.Length > 0 && childCameras[0] != null)
        {
            xrCamera = childCameras[0];
            return xrCamera;
        }

        xrCamera = Camera.main;
        return xrCamera;
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            Instance = null;
        }
    }

    private void OnValidate()
    {
        fadeDuration = Mathf.Max(0f, fadeDuration);
        postLoadHoldSeconds = Mathf.Max(0f, postLoadHoldSeconds);
        spinnerDegreesPerSecond = Mathf.Max(1f, spinnerDegreesPerSecond);
    }
}

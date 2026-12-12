using System;
using System.IO;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Video;

/// <summary>
/// Controls the game loop: LEVEL 2: PIPE DREAMS VHS main menu, intro cutscene video,
/// settings, persistent checkpoint save/continue, 11-book tracking, HUD, pause, game over, and victory.
/// </summary>
public class GameManager : MonoBehaviour
{
    public enum GameState { MainMenu, IntroCutscene, EndingCutscene, Playing, Paused, GameOver, Victory }

    [Serializable]
    class CheckpointData
    {
        public float px;
        public float py;
        public float pz;
        public float yaw;
        public float elapsedTime;
        public float flashlightBattery;
        public bool[] collectedBooks;
        public bool doorUnlocked;
    }

    public static GameManager Instance { get; private set; }

    [Header("Scene References")]
    public PlayerController player;
    public SawRunnerAI sawRunner;
    public Camera menuCamera;
    public Transform playerSpawn;
    public Transform sawRunnerSpawn;
    public Transform menuMonsterSpot;
    public ExitDoor exitDoor;
    public BookPickup[] books = new BookPickup[0];
    public CabinetController[] cabinets = new CabinetController[0];

    [Header("Cutscene")]
    public VideoClip introCutscene;
    public VideoClip endingCutscene;
    public int maxCatches = 3;

    [Header("Audio")]
    public AudioClip menuMusic;
    [Range(0f, 1f)] public float menuMusicVolume = 0.65f;

    [Header("Minimap")]
    public Bounds mapBounds = new Bounds(Vector3.zero, new Vector3(132.6f, 10f, 132.6f));
    public Texture2D minimapSchema;

    [Header("Settings")]
    public float mouseSensitivity = 2.0f;
    public float playerFov = 74f;
    public float masterVolume = 1.0f;
    public bool invertY;

    static readonly string[] MenuLabels = { "NEW GAME", "CONTINUE", "SETTINGS", "QUIT" };

    GameState state = GameState.MainMenu;
    bool settingsOpen;
    bool[] collectedFlags = new bool[11];
    int collectedCount;
    float elapsedTime;
    string currentPrompt = "";
    string toastMessage = "";
    float toastTimer;
    int menuSelection;
    bool hasCheckpointCache;
    string checkpointPathCache;
    NavMeshPath reusablePath;
    int cachedTimecodeSeconds = -1;
    string cachedTimecode = "0:00:00";
    int cachedHudBooks = -1;
    string cachedBooksLabel = "BOOKS: 0 / 11";
    VideoPlayer videoPlayer;
    AudioSource videoAudio;
    AudioSource menuMusicSource;
    RenderTexture videoRT;
    bool cutsceneFinishedPending;
    bool cutsceneIsEnding;
    int catchCount;

    Texture2D whiteTex;
    Texture2D darkPanelTex;
    Texture2D menuScrimTex;
    Texture2D highlightTex;
    GUIStyle titleStyle;
    GUIStyle menuBtnStyle;
    GUIStyle menuBtnDisabledStyle;
    GUIStyle hudStyle;
    GUIStyle hudBoldStyle;
    GUIStyle promptStyle;
    GUIStyle vhsMonoStyle;
    GUIStyle centerTitleStyle;

    public GameState CurrentState => state;
    public bool IsPlaying => state == GameState.Playing;
    public int CollectedBooks => collectedCount;

    string CheckpointPath => checkpointPathCache ?? (checkpointPathCache = Path.Combine(Application.persistentDataPath, "checkpoint.json"));

    void Awake()
    {
        Instance = this;
        reusablePath = new NavMeshPath();
        LoadSettings();
        RefreshCheckpointFlag();
    }

    void OnDestroy()
    {
        StopCutscenePlayback();
        if (darkPanelTex != null) Destroy(darkPanelTex);
        if (menuScrimTex != null) Destroy(menuScrimTex);
        if (highlightTex != null) Destroy(highlightTex);
    }

    void Start()
    {
        if (player == null) player = FindFirstObjectByType<PlayerController>();
        if (sawRunner == null) sawRunner = FindFirstObjectByType<SawRunnerAI>();
        if (exitDoor == null) exitDoor = FindFirstObjectByType<ExitDoor>();
        if (books == null || books.Length == 0) books = FindObjectsByType<BookPickup>(FindObjectsSortMode.None);
        if (cabinets == null || cabinets.Length == 0) cabinets = FindObjectsByType<CabinetController>(FindObjectsSortMode.None);

        Array.Sort(books, (a, b) =>
        {
            if (a == null && b == null) return 0;
            if (a == null) return -1;
            if (b == null) return 1;
            return a.bookIndex.CompareTo(b.bookIndex);
        });
        collectedFlags = new bool[Mathf.Max(11, books.Length)];

        EnterMainMenu();
    }

    void Update()
    {
        if (toastTimer > 0f) toastTimer = Mathf.Max(0f, toastTimer - Time.unscaledDeltaTime);

        if (state == GameState.IntroCutscene || state == GameState.EndingCutscene)
        {
            if (cutsceneFinishedPending || Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Escape) || Input.GetKeyDown(KeyCode.Return))
                FinishVideoCutscene();
            return;
        }

        if (state == GameState.Playing)
        {
            elapsedTime += Time.deltaTime;

            if (Input.GetKeyDown(KeyCode.F5) && player != null && !player.IsDying)
                SaveCheckpoint();

            if (Input.GetKeyDown(KeyCode.Escape))
                TogglePause(true);
        }
        else if (state == GameState.Paused)
        {
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                if (settingsOpen) settingsOpen = false;
                else TogglePause(false);
            }
        }
        else if (state == GameState.MainMenu)
        {
            if (settingsOpen)
            {
                if (Input.GetKeyDown(KeyCode.Escape)) settingsOpen = false;
                return;
            }
            if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S))
                menuSelection = (menuSelection + 1) % 4;
            if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W))
                menuSelection = (menuSelection + 3) % 4;
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.Space))
                ActivateMenuOption(menuSelection);
        }
    }

    public bool HasCheckpoint()
    {
        return hasCheckpointCache;
    }

    void RefreshCheckpointFlag()
    {
        hasCheckpointCache = File.Exists(CheckpointPath);
    }

    void EnterMainMenu()
    {
        StopCutscenePlayback();
        state = GameState.MainMenu;
        settingsOpen = false;
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        currentPrompt = "";
        RefreshCheckpointFlag();

        if (menuCamera != null) menuCamera.gameObject.SetActive(true);
        if (player != null)
        {
            player.CancelDeath();
            if (player.playerCamera != null) player.playerCamera.gameObject.SetActive(false);
        }
        EnsureActiveAudioListener(false);
        UpdateMenuMusic(true);

        if (exitDoor != null) exitDoor.ResetDoor(false);

        if (sawRunner != null)
        {
            sawRunner.StopVoice();
            sawRunner.SetActiveAI(false);
            if (menuMonsterSpot != null)
                sawRunner.WarpTo(menuMonsterSpot.position, menuMonsterSpot.rotation);
        }
    }

    public void StartNewGame()
    {
        if (File.Exists(CheckpointPath))
        {
            try { File.Delete(CheckpointPath); } catch { }
        }
        RefreshCheckpointFlag();

        collectedCount = 0;
        for (int i = 0; i < collectedFlags.Length; i++) collectedFlags[i] = false;
        elapsedTime = 0f;
        catchCount = 0;

        ResetWorldEntities(false);

        Vector3 spawnPos = playerSpawn != null ? playerSpawn.position : new Vector3(0f, 0.1f, 0f);
        float spawnYaw = playerSpawn != null ? playerSpawn.eulerAngles.y : 0f;
        if (player != null) player.ResetForRun(spawnPos, spawnYaw, 100f);

        if (introCutscene != null)
        {
            StartIntroCutscene();
            return;
        }

        BeginGameplayCameraAndAI(
            sawRunnerSpawn != null ? sawRunnerSpawn.position : spawnPos + new Vector3(0f, 0f, 25f),
            sawRunnerSpawn != null ? sawRunnerSpawn.rotation : Quaternion.identity);

        ShowToast("Find all 11 books to unlock the Exit Door.");
    }

    void StartIntroCutscene()
    {
        StartVideoCutscene(introCutscene, false);
    }

    void StartEndingCutscene()
    {
        StartVideoCutscene(endingCutscene, true);
    }

    void StartVideoCutscene(VideoClip clip, bool isEnding)
    {
        StopCutscenePlayback();
        UpdateMenuMusic(false);
        cutsceneIsEnding = isEnding;
        state = isEnding ? GameState.EndingCutscene : GameState.IntroCutscene;
        cutsceneFinishedPending = false;
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        if (isEnding)
        {
            // Stay in the player's view so the ending reads as a continuation of the escape.
            if (menuCamera != null) menuCamera.gameObject.SetActive(false);
            if (player != null && player.playerCamera != null)
                player.playerCamera.gameObject.SetActive(true);
            EnsureActiveAudioListener(true);
        }
        else
        {
            if (menuCamera != null) menuCamera.gameObject.SetActive(true);
            if (player != null && player.playerCamera != null)
                player.playerCamera.gameObject.SetActive(false);
            EnsureActiveAudioListener(false);
        }
        if (sawRunner != null)
        {
            sawRunner.StopVoice();
            sawRunner.SetActiveAI(false);
        }

        int w = Mathf.Clamp((int)clip.width, 640, 1920);
        int h = Mathf.Clamp((int)clip.height, 360, 1080);
        videoRT = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        videoRT.Create();

        if (videoAudio == null) videoAudio = gameObject.AddComponent<AudioSource>();
        videoAudio.playOnAwake = false;
        videoAudio.loop = false;
        videoAudio.mute = false;
        videoAudio.spatialBlend = 0f;
        videoAudio.priority = 0;
        videoAudio.volume = masterVolume;
        videoAudio.Stop();

        if (videoPlayer == null) videoPlayer = gameObject.AddComponent<VideoPlayer>();
        videoPlayer.playOnAwake = false;
        videoPlayer.source = VideoSource.VideoClip;
        videoPlayer.clip = clip;
        videoPlayer.renderMode = VideoRenderMode.RenderTexture;
        videoPlayer.targetTexture = videoRT;
        videoPlayer.isLooping = false;
        if (clip.audioTrackCount > 0)
        {
            videoPlayer.audioOutputMode = VideoAudioOutputMode.AudioSource;
            videoPlayer.controlledAudioTrackCount = 1;
            videoPlayer.EnableAudioTrack(0, true);
            videoPlayer.SetTargetAudioSource(0, videoAudio);
        }
        else
        {
            videoPlayer.audioOutputMode = VideoAudioOutputMode.None;
            videoPlayer.controlledAudioTrackCount = 0;
        }
        videoPlayer.prepareCompleted -= OnCutscenePrepared;
        videoPlayer.prepareCompleted += OnCutscenePrepared;
        videoPlayer.loopPointReached -= OnCutsceneEnded;
        videoPlayer.loopPointReached += OnCutsceneEnded;

        // Rewind a player left in finished/prepared state by a previous run; without this
        // the second Prepare() is a no-op and prepareCompleted never fires (black screen).
        videoPlayer.Stop();
        videoPlayer.Prepare();
        if (videoPlayer.isPrepared) OnCutscenePrepared(videoPlayer);
    }

    void OnCutscenePrepared(VideoPlayer vp)
    {
        if ((state != GameState.IntroCutscene && state != GameState.EndingCutscene) || vp == null) return;
        if (vp.clip != null && vp.clip.audioTrackCount > 0)
        {
            vp.EnableAudioTrack(0, true);
            vp.SetTargetAudioSource(0, videoAudio);
        }
        if (videoAudio != null)
        {
            videoAudio.mute = false;
            videoAudio.volume = masterVolume;
        }
        vp.Play();
    }

    void OnCutsceneEnded(VideoPlayer vp)
    {
        cutsceneFinishedPending = true;
    }

    void FinishVideoCutscene()
    {
        bool wasEnding = cutsceneIsEnding;
        StopCutscenePlayback();
        if (wasEnding)
        {
            EnterVictoryOverlay();
            return;
        }
        FinishIntroCutscene();
    }

    void FinishIntroCutscene()
    {
        StopCutscenePlayback();
        Vector3 spawnPos = playerSpawn != null ? playerSpawn.position : new Vector3(0f, 0.1f, 0f);
        BeginGameplayCameraAndAI(
            sawRunnerSpawn != null ? sawRunnerSpawn.position : spawnPos + new Vector3(0f, 0f, 25f),
            sawRunnerSpawn != null ? sawRunnerSpawn.rotation : Quaternion.identity);
        ShowToast("Find all 11 books to unlock the Exit Door.");
    }

    void StopCutscenePlayback()
    {
        cutsceneFinishedPending = false;
        cutsceneIsEnding = false;
        if (videoPlayer != null)
        {
            videoPlayer.prepareCompleted -= OnCutscenePrepared;
            videoPlayer.loopPointReached -= OnCutsceneEnded;
            videoPlayer.Stop();
            videoPlayer.targetTexture = null;
        }
        if (videoAudio != null && videoAudio.isPlaying) videoAudio.Stop();
        if (videoRT != null)
        {
            videoRT.Release();
            Destroy(videoRT);
            videoRT = null;
        }
    }

    void EnsureActiveAudioListener(bool gameplayActive)
    {
        AudioListener.volume = masterVolume;
        AudioListener.pause = false;

        AudioListener menuListener = menuCamera != null ? menuCamera.GetComponent<AudioListener>() : null;
        if (!gameplayActive && menuCamera != null && menuListener == null)
            menuListener = menuCamera.gameObject.AddComponent<AudioListener>();

        AudioListener playerListener = (player != null && player.playerCamera != null)
            ? player.playerCamera.GetComponent<AudioListener>()
            : null;

        if (menuListener != null) menuListener.enabled = !gameplayActive;
        if (playerListener != null) playerListener.enabled = gameplayActive;
    }

    void UpdateMenuMusic(bool shouldPlay)
    {
        if (menuMusic == null) return;
        if (menuMusicSource == null)
        {
            menuMusicSource = gameObject.AddComponent<AudioSource>();
            menuMusicSource.playOnAwake = false;
            menuMusicSource.loop = true;
            menuMusicSource.spatialBlend = 0f;
            menuMusicSource.ignoreListenerPause = true;
        }

        menuMusicSource.volume = menuMusicVolume;
        if (shouldPlay)
        {
            if (menuMusicSource.clip != menuMusic) menuMusicSource.clip = menuMusic;
            if (!menuMusicSource.isPlaying) menuMusicSource.Play();
        }
        else if (menuMusicSource.isPlaying)
        {
            menuMusicSource.Stop();
        }
    }

    public void ContinueFromCheckpoint()
    {
        if (!File.Exists(CheckpointPath))
        {
            StartNewGame();
            return;
        }

        CheckpointData data;
        try
        {
            data = JsonUtility.FromJson<CheckpointData>(File.ReadAllText(CheckpointPath));
        }
        catch
        {
            StartNewGame();
            return;
        }

        if (data == null)
        {
            StartNewGame();
            return;
        }

        int len = collectedFlags.Length;
        collectedCount = 0;
        for (int i = 0; i < len; i++)
        {
            bool flag = data.collectedBooks != null && i < data.collectedBooks.Length && data.collectedBooks[i];
            collectedFlags[i] = flag;
            if (flag) collectedCount++;
        }

        elapsedTime = Mathf.Max(0f, data.elapsedTime);
        bool unlocked = data.doorUnlocked || collectedCount >= 11;
        ResetWorldEntities(unlocked);

        Vector3 savedPos = new Vector3(data.px, data.py, data.pz);
        if (player != null) player.ResetForRun(savedPos, data.yaw, data.flashlightBattery);

        Vector3 safeMonsterPos = FindSafeMonsterPosition(savedPos, 20f);
        BeginGameplayCameraAndAI(safeMonsterPos, Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f));

        if (sawRunner != null && collectedCount > 0)
            sawRunner.ApplyBookPressure(savedPos, collectedCount);

        ShowToast($"Resumed Checkpoint ({collectedCount}/11 Books)");
    }

    void ResetWorldEntities(bool doorUnlocked)
    {
        for (int i = 0; i < books.Length; i++)
        {
            if (books[i] == null) continue;
            int idx = books[i].bookIndex;
            bool isCollected = idx >= 0 && idx < collectedFlags.Length && collectedFlags[idx];
            books[i].ResetBook(isCollected);
        }

        for (int i = 0; i < cabinets.Length; i++)
        {
            if (cabinets[i] != null) cabinets[i].ResetCabinet();
        }

        if (exitDoor != null)
            exitDoor.ResetDoor(doorUnlocked);
    }

    void BeginGameplayCameraAndAI(Vector3 monsterPos, Quaternion monsterRot)
    {
        state = GameState.Playing;
        settingsOpen = false;
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
        currentPrompt = "";

        if (menuCamera != null) menuCamera.gameObject.SetActive(false);
        if (player != null && player.playerCamera != null)
        {
            player.playerCamera.gameObject.SetActive(true);
            player.playerCamera.fieldOfView = playerFov;
        }
        EnsureActiveAudioListener(true);
        UpdateMenuMusic(false);

        if (sawRunner != null)
        {
            sawRunner.SetActiveAI(true);
            sawRunner.ResetToPatrol(monsterPos, monsterRot);
        }
    }

    Vector3 FindSafeMonsterPosition(Vector3 avoidPos, float minDistance)
    {
        NavMeshPath path = reusablePath ?? (reusablePath = new NavMeshPath());
        if (sawRunner != null)
        {
            Bounds b = sawRunner.patrolBounds;
            for (int i = 0; i < 40; i++)
            {
                Vector3 candidate = new Vector3(
                    UnityEngine.Random.Range(b.min.x, b.max.x),
                    avoidPos.y + UnityEngine.Random.Range(-1f, 1f),
                    UnityEngine.Random.Range(b.min.z, b.max.z));
                if (NavMesh.SamplePosition(candidate, out NavMeshHit hit, 6f, NavMesh.AllAreas))
                {
                    if (Vector3.Distance(hit.position, avoidPos) >= minDistance &&
                        NavMesh.CalculatePath(avoidPos, hit.position, NavMesh.AllAreas, path) &&
                        path.status == NavMeshPathStatus.PathComplete)
                    {
                        return hit.position;
                    }
                }
            }
        }

        // Deterministic fallback across known landmarks that preserves >= minDistance if possible
        Vector3 bestFallback = sawRunnerSpawn != null ? sawRunnerSpawn.position : avoidPos + Vector3.forward * minDistance;
        float bestDist = Vector3.Distance(bestFallback, avoidPos);

        void Consider(Vector3 p)
        {
            if (NavMesh.SamplePosition(p, out NavMeshHit hit, 3f, NavMesh.AllAreas) &&
                NavMesh.CalculatePath(avoidPos, hit.position, NavMesh.AllAreas, path) &&
                path.status == NavMeshPathStatus.PathComplete)
            {
                float d = Vector3.Distance(hit.position, avoidPos);
                if (d > bestDist)
                {
                    bestDist = d;
                    bestFallback = hit.position;
                }
            }
        }

        if (playerSpawn != null) Consider(playerSpawn.position);
        if (sawRunnerSpawn != null) Consider(sawRunnerSpawn.position);
        if (exitDoor != null) Consider(exitDoor.transform.position);
        if (books != null)
        {
            for (int i = 0; i < books.Length; i++)
            {
                if (books[i] != null) Consider(books[i].transform.position);
            }
        }
        return bestFallback;
    }

    public void SaveCheckpoint()
    {
        if (player == null) return;
        CheckpointData data = new CheckpointData
        {
            px = player.transform.position.x,
            py = player.transform.position.y,
            pz = player.transform.position.z,
            yaw = player.Yaw,
            elapsedTime = elapsedTime,
            flashlightBattery = player.flashlightBattery,
            collectedBooks = (bool[])collectedFlags.Clone(),
            doorUnlocked = collectedCount >= 11
        };

        try
        {
            File.WriteAllText(CheckpointPath, JsonUtility.ToJson(data, true));
            hasCheckpointCache = true;
            ShowToast($"CHECKPOINT SAVED ({collectedCount}/11)");
        }
        catch (Exception e)
        {
            Debug.LogWarning("[GameManager] Failed to save checkpoint: " + e.Message);
        }
    }

    public void CollectBook(int bookIndex)
    {
        if (bookIndex >= 0 && bookIndex < collectedFlags.Length)
        {
            if (collectedFlags[bookIndex]) return;
            collectedFlags[bookIndex] = true;
        }

        collectedCount = Mathf.Min(11, collectedCount + 1);

        if (sawRunner != null && player != null)
            sawRunner.ApplyBookPressure(player.transform.position, collectedCount);

        if (collectedCount >= 11 && exitDoor != null)
        {
            exitDoor.SetUnlocked(true);
            SaveCheckpoint();
            ShowToast("ALL 11 BOOKS COLLECTED! Exit Door Unlocked!");
        }
        else
        {
            SaveCheckpoint();
        }
    }

    public void SetPrompt(string text)
    {
        currentPrompt = text ?? "";
    }

    public void ShowToast(string message)
    {
        toastMessage = message ?? "";
        toastTimer = 3.0f;
    }

    void TogglePause(bool pause)
    {
        state = pause ? GameState.Paused : GameState.Playing;
        settingsOpen = false;
        Time.timeScale = pause ? 0f : 1f;
        Cursor.lockState = pause ? CursorLockMode.None : CursorLockMode.Locked;
        Cursor.visible = pause;
        if (sawRunner != null) sawRunner.SetVoicePaused(pause);
    }

    public void GameOver()
    {
        if (state != GameState.Playing) return;
        state = GameState.GameOver;
        UpdateMenuMusic(false);
        catchCount++;
        Time.timeScale = 0f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        // Let SawRunner's catch voice line keep playing over the Game Over overlay
        if (sawRunner != null) sawRunner.SetActiveAI(false);

        // Third catch destroys every checkpoint: the run can only restart from scratch.
        if (catchCount >= maxCatches && File.Exists(CheckpointPath))
        {
            try
            {
                File.Delete(CheckpointPath);
                ShowToast("ALL CHECKPOINTS DESTROYED");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[GameManager] Failed to delete checkpoint: " + e.Message);
            }
        }

        RefreshCheckpointFlag();
    }

    public void TriggerVictory()
    {
        if (state != GameState.Playing) return;
        if (sawRunner != null)
        {
            sawRunner.StopVoice();
            sawRunner.SetActiveAI(false);
        }

        if (endingCutscene != null)
        {
            StartEndingCutscene();
            return;
        }

        EnterVictoryOverlay();
    }

    void EnterVictoryOverlay()
    {
        state = GameState.Victory;
        UpdateMenuMusic(false);
        Time.timeScale = 0f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        if (sawRunner != null)
        {
            sawRunner.StopVoice();
            sawRunner.SetActiveAI(false);
        }
    }

    void QuitGame()
    {
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }

    void LoadSettings()
    {
        mouseSensitivity = PlayerPrefs.GetFloat("HW_Sens", 2.0f);
        playerFov = PlayerPrefs.GetFloat("HW_FOV", 74f);
        masterVolume = PlayerPrefs.GetFloat("HW_Vol", 1.0f);
        invertY = PlayerPrefs.GetInt("HW_InvY", 0) == 1;
        AudioListener.volume = masterVolume;
    }

    void SaveSettings()
    {
        PlayerPrefs.SetFloat("HW_Sens", mouseSensitivity);
        PlayerPrefs.SetFloat("HW_FOV", playerFov);
        PlayerPrefs.SetFloat("HW_Vol", masterVolume);
        PlayerPrefs.SetInt("HW_InvY", invertY ? 1 : 0);
        PlayerPrefs.Save();
        AudioListener.volume = masterVolume;
    }

    void ActivateMenuOption(int idx)
    {
        switch (idx)
        {
            case 0: StartNewGame(); break;
            case 1: if (HasCheckpoint()) ContinueFromCheckpoint(); break;
            case 2: settingsOpen = true; break;
            case 3: QuitGame(); break;
        }
    }

    void EnsureGUI()
    {
        if (whiteTex == null)
        {
            whiteTex = Texture2D.whiteTexture;
            darkPanelTex = MakeSolidTex(new Color(0.03f, 0.035f, 0.03f, 0.88f));
            menuScrimTex = MakeHorizontalGradientTex(new Color(0.02f, 0.026f, 0.022f, 0.84f), new Color(0.02f, 0.026f, 0.022f, 0f));
            highlightTex = MakeHorizontalGradientTex(new Color(0.48f, 0.54f, 0.40f, 0.42f), new Color(0.48f, 0.54f, 0.40f, 0f));
        }

        if (titleStyle == null)
        {
            titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 54,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.UpperLeft
            };
            titleStyle.normal.textColor = new Color(0.95f, 0.96f, 0.97f, 1f);

            menuBtnStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 26,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(14, 10, 4, 4)
            };
            menuBtnStyle.normal.textColor = new Color(0.92f, 0.93f, 0.95f, 1f);

            menuBtnDisabledStyle = new GUIStyle(menuBtnStyle);
            menuBtnDisabledStyle.normal.textColor = new Color(0.45f, 0.47f, 0.50f, 0.75f);

            hudStyle = new GUIStyle(GUI.skin.label) { fontSize = 18 };
            hudStyle.normal.textColor = new Color(0.92f, 0.94f, 0.96f, 1f);

            hudBoldStyle = new GUIStyle(hudStyle) { fontSize = 22, fontStyle = FontStyle.Bold };

            promptStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 20,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            promptStyle.normal.textColor = new Color(0.98f, 0.96f, 0.85f, 1f);

            vhsMonoStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 22,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };
            vhsMonoStyle.normal.textColor = new Color(0.94f, 0.95f, 0.96f, 0.92f);

            centerTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 42,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
            centerTitleStyle.normal.textColor = Color.white;
        }
    }

    static Texture2D MakeSolidTex(Color c)
    {
        Texture2D t = new Texture2D(1, 1);
        t.SetPixel(0, 0, c);
        t.Apply();
        return t;
    }

    static Texture2D MakeHorizontalGradientTex(Color left, Color right)
    {
        Texture2D t = new Texture2D(64, 1);
        for (int x = 0; x < 64; x++)
            t.SetPixel(x, 0, Color.Lerp(left, right, x / 63f));
        t.Apply();
        return t;
    }

    void OnGUI()
    {
        EnsureGUI();

        float scale = Mathf.Clamp(Screen.height / 1080f, 0.6f, 1.5f);
        Matrix4x4 prevMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, new Vector3(scale, scale, 1f));
        float vw = Screen.width / scale;
        float vh = Screen.height / scale;

        if (state == GameState.IntroCutscene || state == GameState.EndingCutscene)
        {
            DrawCutsceneOverlay(vw, vh);
            GUI.matrix = prevMatrix;
            return;
        }

        if (state == GameState.MainMenu)
        {
            DrawVHSFrame(vw, vh, true, 1f);
            if (settingsOpen) DrawSettingsOverlay(vw, vh);
            else DrawMainMenu(vw, vh);
        }
        else if (state == GameState.Playing)
        {
            DrawVHSFrame(vw, vh, false, player != null ? player.Battery01 : 1f);
            DrawMinimap(vw, vh);
            DrawPlayingHUD(vw, vh);
        }
        else if (state == GameState.Paused)
        {
            DrawVHSFrame(vw, vh, false, player != null ? player.Battery01 : 1f);
            DrawMinimap(vw, vh);
            if (settingsOpen) DrawSettingsOverlay(vw, vh);
            else DrawPauseOverlay(vw, vh);
        }
        else if (state == GameState.GameOver)
        {
            bool checkpointsWiped = catchCount >= maxCatches;
            string heading = checkpointsWiped ? "CHECKPOINTS DESTROYED" : $"YOU WERE CAUGHT  ({catchCount}/{maxCatches})";
            DrawEndOverlay(vw, vh, heading, new Color(0.88f, 0.16f, 0.16f), true);
        }
        else if (state == GameState.Victory)
        {
            DrawEndOverlay(vw, vh, "ESCAPED LEVEL 2", new Color(0.25f, 0.92f, 0.45f), false);
        }

        GUI.matrix = prevMatrix;
    }

    void DrawCutsceneOverlay(float vw, float vh)
    {
        Color prev = GUI.color;
        GUI.color = Color.black;
        GUI.DrawTexture(new Rect(0f, 0f, vw, vh), whiteTex);
        GUI.color = Color.white;
        if (videoRT != null)
            GUI.DrawTexture(new Rect(0f, 0f, vw, vh), videoRT, ScaleMode.ScaleToFit, false);

        GUI.Label(new Rect(vw - 320f, vh - 58f, 280f, 34f), "[SPACE] Skip Cutscene", hudStyle);
        if (GUI.Button(new Rect(vw - 140f, vh - 96f, 100f, 32f), "SKIP"))
            FinishVideoCutscene();
        GUI.color = prev;
    }

    void DrawVHSFrame(float vw, float vh, bool isMenu, float battery01)
    {
        float pad = 42f;
        float arm = 48f;
        float thick = 3f;

        Color prev = GUI.color;
        GUI.color = new Color(0.95f, 0.96f, 0.98f, 0.85f);

        // Top-left bracket
        GUI.DrawTexture(new Rect(pad, pad, arm, thick), whiteTex);
        GUI.DrawTexture(new Rect(pad, pad, thick, arm), whiteTex);
        // Top-right bracket
        GUI.DrawTexture(new Rect(vw - pad - arm, pad, arm, thick), whiteTex);
        GUI.DrawTexture(new Rect(vw - pad - thick, pad, thick, arm), whiteTex);
        // Bottom-left bracket
        GUI.DrawTexture(new Rect(pad, vh - pad - thick, arm, thick), whiteTex);
        GUI.DrawTexture(new Rect(pad, vh - pad - arm, thick, arm), whiteTex);
        // Bottom-right bracket
        GUI.DrawTexture(new Rect(vw - pad - arm, vh - pad - thick, arm, thick), whiteTex);
        GUI.DrawTexture(new Rect(vw - pad - thick, vh - pad - arm, thick, arm), whiteTex);

        // REC indicator top-right
        GUI.Label(new Rect(vw - pad - 155f, pad + 26f, 80f, 32f), "REC", vhsMonoStyle);
        bool pulse = ((int)(Time.unscaledTime * 2f) % 2) == 0;
        GUI.color = pulse ? new Color(0.92f, 0.12f, 0.12f, 1f) : new Color(0.55f, 0.08f, 0.08f, 0.7f);
        GUI.DrawTexture(new Rect(vw - pad - 68f, pad + 32f, 18f, 18f), whiteTex);
        GUI.color = new Color(0.95f, 0.96f, 0.98f, 0.85f);
        GUI.Label(new Rect(vw - pad - 68f, pad + 56f, 60f, 28f), ">>", vhsMonoStyle);

        // Timecode bottom-left (formatted at most once per second to avoid OnGUI GC allocations)
        int wholeSeconds = isMenu ? 0 : Mathf.Max(0, (int)elapsedTime);
        if (wholeSeconds != cachedTimecodeSeconds)
        {
            cachedTimecodeSeconds = wholeSeconds;
            int hrs = wholeSeconds / 3600;
            int mins = (wholeSeconds / 60) % 60;
            int secs = wholeSeconds % 60;
            cachedTimecode = $"{hrs}:{mins:D2}:{secs:D2}";
        }
        GUI.Label(new Rect(pad + 34f, vh - pad - 54f, 180f, 34f), cachedTimecode, vhsMonoStyle);

        // Battery icon bottom-right
        float bx = vw - pad - 96f;
        float by = vh - pad - 48f;
        GUI.DrawTexture(new Rect(bx, by, 54f, 24f), whiteTex);
        GUI.color = new Color(0.05f, 0.06f, 0.07f, 0.9f);
        GUI.DrawTexture(new Rect(bx + 3f, by + 3f, 48f, 18f), whiteTex);
        GUI.color = battery01 > 0.25f ? new Color(0.92f, 0.94f, 0.96f, 0.9f) : new Color(0.95f, 0.2f, 0.2f, 0.95f);
        GUI.DrawTexture(new Rect(bx + 5f, by + 5f, 44f * Mathf.Clamp01(battery01), 14f), whiteTex);
        GUI.color = new Color(0.95f, 0.96f, 0.98f, 0.85f);
        GUI.DrawTexture(new Rect(bx + 54f, by + 6f, 5f, 12f), whiteTex);

        GUI.color = prev;
    }

    void DrawMinimap(float vw, float vh)
    {
        if (player == null) return;

        float size = 198f;
        float pad = 42f;
        float x = vw - pad - size - 4f;
        float y = pad + 92f;

        Color prev = GUI.color;
        GUI.color = new Color(0.02f, 0.025f, 0.02f, 0.78f);
        GUI.DrawTexture(new Rect(x, y, size, size), whiteTex);
        GUI.color = new Color(0.92f, 0.94f, 0.88f, 0.5f);
        GUI.DrawTexture(new Rect(x, y, size, 2f), whiteTex);
        GUI.DrawTexture(new Rect(x, y + size - 2f, size, 2f), whiteTex);
        GUI.DrawTexture(new Rect(x, y, 2f, size), whiteTex);
        GUI.DrawTexture(new Rect(x + size - 2f, y, 2f, size), whiteTex);

        Rect map = new Rect(x + 10f, y + 10f, size - 20f, size - 20f);
        Vector3 pPos = player.transform.position;

        if (minimapSchema != null)
        {
            GUI.color = Color.white;
            GUI.DrawTexture(map, minimapSchema);
        }

        Vector3 bmin = mapBounds.min;
        float bx = Mathf.Max(0.01f, mapBounds.size.x);
        float bz = Mathf.Max(0.01f, mapBounds.size.z);

        Vector2 ToMap(Vector3 world)
        {
            float u = (world.x - bmin.x) / bx;
            float v = (world.z - bmin.z) / bz;
            return new Vector2(map.x + u * map.width, map.y + (1f - v) * map.height);
        }

        if (exitDoor != null)
        {
            Vector2 p = ToMap(exitDoor.transform.position);
            GUI.color = collectedCount >= 11 ? new Color(0.2f, 0.92f, 0.45f, 1f) : new Color(0.9f, 0.15f, 0.12f, 1f);
            GUI.DrawTexture(new Rect(p.x - 3.5f, p.y - 3.5f, 7f, 7f), whiteTex);
            GUI.color = new Color(0f, 0f, 0f, 0.9f);
            GUI.DrawTexture(new Rect(p.x - 1.5f, p.y - 1.5f, 3f, 3f), whiteTex);
        }

        Vector2 pc = ToMap(pPos);
        Matrix4x4 prevMatrix = GUI.matrix;
        GUIUtility.RotateAroundPivot(player.Yaw, pc);
        GUI.color = Color.white;
        GUI.DrawTexture(new Rect(pc.x - 1f, pc.y - 9f, 2f, 9f), whiteTex);
        GUI.DrawTexture(new Rect(pc.x - 2.5f, pc.y - 2.5f, 5f, 5f), whiteTex);
        GUI.matrix = prevMatrix;

        GUI.color = prev;
    }

    void DrawMainMenu(float vw, float vh)
    {
        float x = 135f;
        float y = 170f;

        // Subtle dark charcoal-olive left-side scrim for readability without a red wash
        GUI.DrawTexture(new Rect(0f, 0f, 620f, vh), menuScrimTex);

        GUI.Label(new Rect(x, y, 540f, 150f), "LEVEL 2:\nPIPE DREAMS", titleStyle);

        bool canContinue = HasCheckpoint();
        float btnY = y + 205f;
        float rowH = 54f;

        for (int i = 0; i < MenuLabels.Length; i++)
        {
            Rect r = new Rect(x - 10f, btnY + i * rowH, 340f, 44f);
            bool enabled = i != 1 || canContinue;
            bool hovered = r.Contains(Event.current.mousePosition);
            if (hovered) menuSelection = i;

            if ((hovered || menuSelection == i) && enabled)
            {
                GUI.DrawTexture(r, highlightTex);
                Color prev = GUI.color;
                GUI.color = new Color(0.86f, 0.90f, 0.76f, 0.95f);
                GUI.DrawTexture(new Rect(r.x, r.y, 4f, r.height), whiteTex);
                GUI.color = prev;
            }

            GUIStyle st = enabled ? menuBtnStyle : menuBtnDisabledStyle;
            string text = (i == 1 && !canContinue) ? "CONTINUE (NO SAVE)" : MenuLabels[i];
            GUI.Label(r, text, st);

            if (enabled && Event.current.type == EventType.MouseDown && Event.current.button == 0 && hovered)
            {
                Event.current.Use();
                ActivateMenuOption(i);
            }
        }
    }

    void DrawPlayingHUD(float vw, float vh)
    {
        float x = 92f;
        float y = 84f;

        if (collectedCount != cachedHudBooks)
        {
            cachedHudBooks = collectedCount;
            cachedBooksLabel = $"BOOKS: {collectedCount} / 11";
        }
        GUI.Label(new Rect(x, y, 360f, 34f), cachedBooksLabel, hudBoldStyle);
        string obj = collectedCount >= 11 ? "Exit unlocked! Find and open the Exit Door." : "Collect all 11 books. Hide in cabinets [E].";
        GUI.Label(new Rect(x, y + 32f, 520f, 30f), obj, hudStyle);

        if (player != null)
        {
            float barX = x;
            float barY = vh - 135f;
            GUI.color = new Color(0f, 0f, 0f, 0.55f);
            GUI.DrawTexture(new Rect(barX, barY, 220f, 12f), whiteTex);
            GUI.color = new Color(0.86f, 0.88f, 0.90f, 0.9f);
            GUI.DrawTexture(new Rect(barX + 2f, barY + 2f, 216f * player.Stamina01, 8f), whiteTex);
            GUI.color = Color.white;

            GUI.Label(new Rect(barX, barY - 28f, 360f, 26f), "[F] Flashlight   |   [F5] Save Checkpoint", hudStyle);

            if (player.IsHidden)
            {
                GUI.color = new Color(0.25f, 0.95f, 0.55f, 1f);
                GUI.Label(new Rect(barX, barY - 60f, 240f, 28f), "HIDDEN IN CABINET", hudBoldStyle);
                GUI.color = Color.white;
            }
        }

        // Crosshair dot
        GUI.DrawTexture(new Rect(vw * 0.5f - 2f, vh * 0.5f - 2f, 4f, 4f), whiteTex);

        if (!string.IsNullOrEmpty(currentPrompt))
            GUI.Label(new Rect(vw * 0.5f - 260f, vh * 0.5f + 26f, 520f, 38f), currentPrompt, promptStyle);

        if (toastTimer > 0f && !string.IsNullOrEmpty(toastMessage))
            GUI.Label(new Rect(vw * 0.5f - 320f, 82f, 640f, 40f), toastMessage, promptStyle);
    }

    void DrawSettingsOverlay(float vw, float vh)
    {
        float w = 480f;
        float h = 380f;
        Rect box = new Rect((vw - w) * 0.5f, (vh - h) * 0.5f, w, h);
        GUI.DrawTexture(box, darkPanelTex);

        float x = box.x + 36f;
        float y = box.y + 28f;
        GUI.Label(new Rect(x, y, w - 72f, 40f), "SETTINGS", hudBoldStyle);

        y += 58f;
        GUI.Label(new Rect(x, y, 220f, 28f), $"Mouse Sensitivity: {mouseSensitivity:0.0}", hudStyle);
        mouseSensitivity = GUI.HorizontalSlider(new Rect(x + 220f, y + 6f, 180f, 20f), mouseSensitivity, 0.5f, 5.0f);

        y += 52f;
        GUI.Label(new Rect(x, y, 220f, 28f), $"Field of View: {playerFov:0}", hudStyle);
        playerFov = GUI.HorizontalSlider(new Rect(x + 220f, y + 6f, 180f, 20f), playerFov, 60f, 95f);

        y += 52f;
        GUI.Label(new Rect(x, y, 220f, 28f), $"Master Volume: {(int)(masterVolume * 100)}%", hudStyle);
        masterVolume = GUI.HorizontalSlider(new Rect(x + 220f, y + 6f, 180f, 20f), masterVolume, 0f, 1f);
        AudioListener.volume = masterVolume;

        y += 52f;
        invertY = GUI.Toggle(new Rect(x, y, 240f, 28f), invertY, " Invert Look Y");

        if (GUI.Button(new Rect(x, box.yMax - 68f, 180f, 40f), "SAVE & BACK"))
        {
            SaveSettings();
            settingsOpen = false;
        }
    }

    void DrawPauseOverlay(float vw, float vh)
    {
        float w = 360f;
        float h = 340f;
        Rect box = new Rect((vw - w) * 0.5f, (vh - h) * 0.5f, w, h);
        GUI.DrawTexture(box, darkPanelTex);

        GUI.Label(new Rect(box.x, box.y + 24f, w, 46f), "PAUSED", centerTitleStyle);
        float bx = box.x + 60f;
        float bw = w - 120f;

        if (GUI.Button(new Rect(bx, box.y + 94f, bw, 42f), "RESUME")) TogglePause(false);
        if (GUI.Button(new Rect(bx, box.y + 148f, bw, 42f), "SAVE CHECKPOINT"))
        {
            SaveCheckpoint();
            TogglePause(false);
        }
        if (GUI.Button(new Rect(bx, box.y + 202f, bw, 42f), "SETTINGS")) settingsOpen = true;
        if (GUI.Button(new Rect(bx, box.y + 256f, bw, 42f), "MAIN MENU")) EnterMainMenu();
    }

    void DrawEndOverlay(float vw, float vh, string heading, Color tint, bool isGameOver)
    {
        GUI.DrawTexture(new Rect(0f, 0f, vw, vh), darkPanelTex);
        Color prev = GUI.color;
        GUI.color = tint;
        GUI.Label(new Rect(0f, vh * 0.28f, vw, 64f), heading, centerTitleStyle);
        GUI.color = prev;

        TimeSpan ts = TimeSpan.FromSeconds(elapsedTime);
        string summary = $"Books Collected: {collectedCount} / 11   |   Time: {(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}";
        if (isGameOver) summary += $"   |   Caught {catchCount}/{maxCatches}";
        GUI.Label(new Rect(0f, vh * 0.28f + 72f, vw, 34f), summary, promptStyle);
        if (isGameOver && catchCount >= maxCatches)
            GUI.Label(new Rect(0f, vh * 0.28f + 112f, vw, 30f), "All checkpoints destroyed - start a new game.", promptStyle);

        float bw = 260f;
        float bx = (vw - bw) * 0.5f;
        float by = vh * 0.50f;

        if (isGameOver && HasCheckpoint())
        {
            if (GUI.Button(new Rect(bx, by, bw, 46f), "CONTINUE CHECKPOINT"))
                ContinueFromCheckpoint();
            by += 60f;
        }

        if (GUI.Button(new Rect(bx, by, bw, 46f), "NEW GAME"))
            StartNewGame();
        if (GUI.Button(new Rect(bx, by + 60f, bw, 46f), "MAIN MENU"))
            EnterMainMenu();
    }
}

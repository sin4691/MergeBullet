using MergeBullet.Components;
using MergeBullet.Meta;
using MergeBullet.Systems;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace MergeBullet.UI
{
    /// <summary>
    /// UI Toolkit HUD 컨트롤러. 레이아웃은 GameHud.uxml, 스타일은 GameHud.uss에 있고, 여기서는 값만 채운다.
    /// ECS에서 체력·게임 상태·기록·레벨을 읽어 그리고, ECS에는 재시작 요청과 업그레이드 선택만 쓴다.
    /// 로비로 가는 건 씬 이동이라 여기서 직접 하고, 남은 엔티티 정리는 GameSceneExitCleanupSystem이 한다.
    /// 판이 끝나면 코인 보상을 저장 데이터(SaveSystem)에 반영한다.
    /// 화면 문구는 전부 L10n(UI 문자열 표)에서 가져온다. 언어는 로비에서만 바꾸므로 켜질 때 한 번 채운다.
    /// 메인 씬(SubScene 밖)에 둔다.
    /// </summary>
    [RequireComponent(typeof(UIDocument))]
    // 체력바를 플레이어 화면 위치에 맞추려면 카메라(GameCamera.LateUpdate)가 먼저 움직여야 한다
    [DefaultExecutionOrder(100)]
    public class GameHud : MonoBehaviour
    {
        const int ChoiceCount = 3;
        static readonly Color HealthLowColor = new Color(0.9f, 0.2f, 0.2f);
        static readonly Color HealthFullColor = new Color(0.3f, 0.85f, 0.4f);

        // UXML의 고정 문구: 요소 이름 → 문자열 키
        static readonly (string Element, string Key)[] StaticTexts =
        {
            ("boss-name", "hud.boss"),
            ("levelup-title", "levelup.title"),
            ("levelup-hint", "levelup.hint"),
            ("gameover-title", "gameover.title"),
            ("restart-button", "gameover.retry"),
            ("lobby-button", "gameover.lobby"),
            ("pause-title", "pause.title"),
            ("resume-button", "pause.resume"),
            ("pause-lobby-button", "pause.lobby"),
        };

        World _world;
        EntityQuery _playerQuery;
        EntityQuery _gameQuery;
        EntityQuery _statsQuery;
        EntityQuery _progressQuery;
        EntityQuery _offerQuery;
        EntityQuery _bossQuery;
        EntityQuery _dungeonQuery;

        // 플레이어 발밑에서 따라가는 체력바: 머리 위보다 아래가 총알·적에 덜 가려진다
        const float HpBarGap = 0.08f;

        VisualElement _hpBar;
        VisualElement _hpFill;
        Label _levelText;
        VisualElement _xpFill;
        Label _timeText;
        Label _killText;
        VisualElement _bossBar;
        VisualElement _bossFill;
        VisualElement _levelUp;
        Label _levelUpTitle;
        Label _levelUpHint;
        readonly Button[] _choiceButtons = new Button[ChoiceCount];
        readonly Label[] _choiceTitles = new Label[ChoiceCount];
        readonly Label[] _choiceDescs = new Label[ChoiceCount];
        VisualElement _gameOver;
        Label _finalText;
        Label _rewardText;
        Label _gameOverTitle;
        Button _restartButton;
        Button _lobbyButton;
        VisualElement _pause;
        SettingsPanel _settings;

        // 값이 바뀔 때만 문자열을 새로 만든다 (매 프레임 문자열 할당 → GC 방지)
        int _shownSeconds = -1;
        int _shownFloor = -1;
        DungeonMinimap _minimap;
        DungeonShopHud _shopHud;
        EntityQuery _pickupQuery;
        int _shownKills = -1;
        int _shownLevel = -1;
        bool _shownGameOver;
        bool _shownPaused;
        // 이번 판 보상을 이미 받았는지 (게임 오버 화면이 떠 있는 동안 한 번만 지급)
        bool _rewarded;
        RunReward _reward;
        // 지금 보여 주는 선택지가 몇 레벨 것인지 (-1: 닫힘). 연속 레벨업이면 열린 채로 내용만 바뀐다
        int _shownOfferLevel;

        void OnEnable()
        {
            VisualElement root = GetComponent<UIDocument>().rootVisualElement;
            L10n.ApplyFont(root);
            foreach ((string element, string key) in StaticTexts)
                root.Q<TextElement>(element).text = L10n.ForInput(key);

            VisualElement hud = root.Q("hud");
            SafeArea.Fit(hud);
            // 휴대폰(과 에디터 시험)에서만 가상 조이스틱. 맨 앞(index 0)에 넣어야 다른 UI 뒤에 깔린다
            if (Application.isMobilePlatform || Application.isEditor)
                hud.Insert(0, new TouchJoystick());
            // 휴대폰: 오른쪽 아래 구르기 버튼 (키보드 Space·패드 A 대신). 누르는 순간 구른다 (손을 뗄 때가 아니라)
            if (L10n.IsTouch)
            {
                var dodgeButton = new Button { text = "ROLL", focusable = false };
                dodgeButton.AddToClassList("dodge-button");
                dodgeButton.RegisterCallback<PointerDownEvent>(_ => VirtualStickInput.Dodge = true, TrickleDown.TrickleDown);
                hud.Add(dodgeButton);
            }
            // 레벨업 카드의 1/2/3 키 표시는 키보드가 없는 휴대폰에서 숨긴다
            if (L10n.IsTouch)
                root.Query<Label>(className: "choice-key").ForEach(label => label.style.display = DisplayStyle.None);

            _hpBar = root.Q("hp-bar");
            _hpFill = root.Q("hp-fill");
            _levelText = root.Q<Label>("level-text");
            _xpFill = root.Q("xp-fill");
            _timeText = root.Q<Label>("time-text");
            _killText = root.Q<Label>("kill-text");
            _bossBar = root.Q("boss-bar");
            _bossFill = root.Q("boss-fill");
            _levelUp = root.Q("level-up");
            _levelUpTitle = root.Q<Label>("levelup-title");
            _levelUpHint = root.Q<Label>("levelup-hint");
            _gameOver = root.Q("game-over");
            _gameOverTitle = root.Q<Label>("gameover-title");
            _finalText = root.Q<Label>("final-text");
            _rewardText = root.Q<Label>("reward-text");
            _restartButton = root.Q<Button>("restart-button");
            _restartButton.clicked += RequestRestart;
            _lobbyButton = root.Q<Button>("lobby-button");
            _lobbyButton.clicked += GoToLobby;

            _minimap = new DungeonMinimap(root.Q("minimap"));
            _shopHud = new DungeonShopHud(root);
            _pause = root.Q("pause");
            _settings = new SettingsPanel(root.Q("pause-settings"));
            root.Q<Button>("pause-button").clicked += () => SetPaused(true);
            root.Q<Button>("resume-button").clicked += () => SetPaused(false);
            root.Q<Button>("pause-lobby-button").clicked += QuitRunToLobby;

            for (int i = 0; i < ChoiceCount; i++)
            {
                int index = i; // 람다가 반복 변수 대신 이 복사본을 잡도록
                _choiceButtons[i] = root.Q<Button>($"choice-{i}");
                _choiceTitles[i] = root.Q<Label>($"choice-{i}-title");
                _choiceDescs[i] = root.Q<Label>($"choice-{i}-desc");
                _choiceButtons[i].clicked += () => SelectUpgrade(index);
            }

            // UIDocument가 다시 켜지면 화면이 새로 만들어지므로 다음 Update에서 전부 다시 그리게 한다
            _shownSeconds = _shownKills = _shownLevel = _shownFloor = -1;
            _shownGameOver = true;
            _shownPaused = true;
            _shownOfferLevel = int.MinValue;
        }

        void OnDisable()
        {
            if (_restartButton != null) _restartButton.clicked -= RequestRestart;
            if (_lobbyButton != null) _lobbyButton.clicked -= GoToLobby;
            // 선택지 버튼은 UIDocument와 함께 새로 만들어지므로 따로 해제하지 않는다
        }

        void Update()
        {
            if (!TryBindWorld()) return;

            // 이 값들을 쓰는 잡(PlayerDamage, EnemyDeath)이 아직 돌고 있을 수 있다.
            // EntityQuery로 직접 읽을 땐 그 잡을 먼저 끝내야 안전 검사 예외가 나지 않는다
            _playerQuery.CompleteDependency();
            _gameQuery.CompleteDependency();
            _statsQuery.CompleteDependency();
            _progressQuery.CompleteDependency();
            _offerQuery.CompleteDependency();
            _bossQuery.CompleteDependency();

            if (_playerQuery.TryGetSingleton(out PlayerHealth health))
                ShowHealth(health);

            _statsQuery.TryGetSingleton(out GameStats stats);
            ShowStats(stats);
            ShowBoss();
            ShowMinimap();

            if (_progressQuery.TryGetSingleton(out PlayerProgress progress))
                ShowLevel(progress);

            _offerQuery.TryGetSingleton(out LevelUpOffer offer);
            ShowLevelUp(offer, progress.Level);

            _gameQuery.TryGetSingleton(out GameState game);
            // 판이 끝난 순간 한 번만 코인을 지급·저장한다 (게임 오버 화면을 그리기 전에)
            if (game.IsGameOver && !_rewarded)
            {
                _reward = SaveSystem.AwardRun(stats, game.Cleared);
                _rewarded = true;
            }
            else if (!game.IsGameOver)
            {
                _rewarded = false;
            }

            ShowGameOver(game, stats);
            ShowPause(game.Paused && !game.IsGameOver);

            HandleKeys(game, offer);
        }

        void HandleKeys(GameState game, LevelUpOffer offer)
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;

            if (game.IsGameOver)
            {
                if (keyboard.rKey.wasPressedThisFrame) RequestRestart();
                else if (keyboard.escapeKey.wasPressedThisFrame) GoToLobby();
                return;
            }

            // Esc(안드로이드 뒤로 가기도 Esc로 들어온다): 일시정지 켜고 끄기. 레벨업 선택 중에는 무시
            if (keyboard.escapeKey.wasPressedThisFrame && !offer.Active)
            {
                SetPaused(!game.Paused);
                return;
            }
            if (game.Paused) return;

            if (!offer.Active || offer.Selected >= 0) return;
            if (keyboard.digit1Key.wasPressedThisFrame || keyboard.numpad1Key.wasPressedThisFrame) SelectUpgrade(0);
            else if (keyboard.digit2Key.wasPressedThisFrame || keyboard.numpad2Key.wasPressedThisFrame) SelectUpgrade(1);
            else if (keyboard.digit3Key.wasPressedThisFrame || keyboard.numpad3Key.wasPressedThisFrame) SelectUpgrade(2);
        }

        // 기본 월드는 Play마다 새로 만들어지므로, 바뀌었으면 쿼리를 다시 만든다
        bool TryBindWorld()
        {
            World world = World.DefaultGameObjectInjectionWorld;
            if (world == null || !world.IsCreated) return false;
            if (world == _world) return true;

            _world = world;
            EntityManager em = world.EntityManager;
            _playerQuery = em.CreateEntityQuery(typeof(PlayerHealth), typeof(PlayerPosition), typeof(Player));
            _gameQuery = em.CreateEntityQuery(typeof(GameState));
            _statsQuery = em.CreateEntityQuery(typeof(GameStats));
            _progressQuery = em.CreateEntityQuery(typeof(PlayerProgress));
            _offerQuery = em.CreateEntityQuery(typeof(LevelUpOffer));
            _bossQuery = em.CreateEntityQuery(typeof(Boss), typeof(Enemy), typeof(EnemyHealth));
            _dungeonQuery = em.CreateEntityQuery(typeof(DungeonState));
            _pickupQuery = em.CreateEntityQuery(typeof(DungeonPickup));
            return true;
        }

        void ShowHealth(PlayerHealth health)
        {
            float ratio = health.Max > 0f ? Mathf.Clamp01(health.Value / health.Max) : 0f;
            _hpFill.style.width = Length.Percent(ratio * 100f);
            _hpFill.style.backgroundColor = Color.Lerp(HealthLowColor, HealthFullColor, ratio);
        }

        // 체력바를 플레이어 바로 아래에 둔다. 카메라가 이번 프레임 위치로 옮겨진 뒤(LateUpdate)라야 어긋나지 않는다
        void LateUpdate()
        {
            Camera cam = Camera.main;
            if (cam == null || _hpBar?.panel == null || _world == null || !_world.IsCreated) return;

            _playerQuery.CompleteDependency();
            if (!_playerQuery.TryGetSingleton(out PlayerPosition position) || !_playerQuery.TryGetSingleton(out Player player))
                return;

            var feet = new Vector3(position.Value.x, position.Value.y - player.Radius - HpBarGap, 0f);
            Vector2 onPanel = RuntimePanelUtils.CameraTransformWorldToPanel(_hpBar.panel, feet, cam);
            // 패널 좌표 → 부모(안전 영역만큼 들어간 HUD) 기준 좌표
            Vector2 local = onPanel - _hpBar.parent.worldBound.position;
            _hpBar.style.left = local.x;
            _hpBar.style.top = local.y;
        }

        void ShowLevel(PlayerProgress progress)
        {
            int span = progress.NextLevelXp - progress.PrevLevelXp;
            float ratio = span > 0 ? Mathf.Clamp01((float)(progress.Experience - progress.PrevLevelXp) / span) : 0f;
            _xpFill.style.width = Length.Percent(ratio * 100f);

            if (progress.Level == _shownLevel) return;
            _shownLevel = progress.Level;
            _levelText.text = L10n.Get("hud.level", progress.Level);
        }

        // 방 정보는 메인 스레드 시스템(DungeonGenerate·DungeonRoom)만 써서 기다릴 잡이 없다
        void ShowMinimap()
        {
            if (!_dungeonQuery.TryGetSingletonEntity<DungeonState>(out Entity entity))
            {
                _minimap.Hide();
                _shopHud.Hide();
                return;
            }
            EntityManager em = _world.EntityManager;
            DungeonState dungeon = em.GetComponentData<DungeonState>(entity);
            if (dungeon.RoomCount == 0 || !em.HasBuffer<DungeonRoom>(entity))
            {
                _minimap.Hide();
                _shopHud.Hide();
                return;
            }
            _minimap.Show(em.GetBuffer<DungeonRoom>(entity, true), dungeon);
            uint owned = em.HasComponent<PlayerItems>(entity) ? em.GetComponentData<PlayerItems>(entity).Owned : 0u;
            _shopHud.Show(dungeon, _pickupQuery, owned);
        }

        void ShowStats(GameStats stats)
        {
            int seconds = Mathf.FloorToInt(stats.SurvivalTime);
            // 던전 모드면 시간 앞에 층 (예: 2F  03:15). DungeonState는 메인 스레드 시스템만 써서 기다릴 잡이 없다
            // 층을 아직 안 만들었으면(벤치마크처럼 던전을 끈 경우) 층을 보이지 않는다
            int floor = _dungeonQuery.TryGetSingleton(out DungeonState dungeon) && dungeon.RoomCount > 0 ? dungeon.Floor : 0;
            if (seconds != _shownSeconds || floor != _shownFloor)
            {
                _shownSeconds = seconds;
                _shownFloor = floor;
                _timeText.text = floor > 0 ? $"{floor}F  {FormatTime(seconds)}" : FormatTime(seconds);
            }

            if (stats.Kills != _shownKills)
            {
                _shownKills = stats.Kills;
                _killText.text = L10n.Get("hud.kills", stats.Kills);
            }
        }

        // 보스가 있으면 첫 번째 보스의 체력 비율을 보여 준다 (Temp 할당이라 GC가 생기지 않는다)
        void ShowBoss()
        {
            bool hasBoss = !_bossQuery.IsEmpty;
            _bossBar.style.display = hasBoss ? DisplayStyle.Flex : DisplayStyle.None;
            if (!hasBoss) return;

            using var healths = _bossQuery.ToComponentDataArray<EnemyHealth>(Unity.Collections.Allocator.Temp);
            using var enemies = _bossQuery.ToComponentDataArray<Enemy>(Unity.Collections.Allocator.Temp);
            float ratio = enemies[0].MaxHealth > 0f ? Mathf.Clamp01(healths[0].Value / enemies[0].MaxHealth) : 0f;
            _bossFill.style.width = Length.Percent(ratio * 100f);
        }

        void ShowLevelUp(LevelUpOffer offer, int level)
        {
            // 레벨만으로 구분하면 같은 레벨에서 이어서 열린 선택지(보물 방 아이템의 증강)가 새로 그려지지 않으므로 내용도 섞는다
            int offerLevel = offer.Active
                ? unchecked(level * 7919 + (offer.IsAugment ? 104729 : 0)
                    + (offer.IsAugment
                        ? (int)offer.Augment0 * 31 + (int)offer.Augment1 * 961 + (int)offer.Augment2 * 29791
                        : (int)offer.Choice0 * 31 + (int)offer.Choice1 * 961 + (int)offer.Choice2 * 29791))
                : -1;
            if (offerLevel == _shownOfferLevel) return;
            _shownOfferLevel = offerLevel;

            _levelUp.style.display = offer.Active ? DisplayStyle.Flex : DisplayStyle.None;
            if (!offer.Active) return;

            // 증강은 같은 화면을 황금색으로 바꿔 쓴다 (USS .augment)
            _levelUp.EnableInClassList("augment", offer.IsAugment);
            _levelUpTitle.text = L10n.Get(offer.IsAugment ? "augment.title" : "levelup.title");
            _levelUpHint.text = L10n.ForInput(offer.IsAugment ? "augment.hint" : "levelup.hint");

            for (int i = 0; i < ChoiceCount; i++)
            {
                // 남은 증강이 3개보다 적으면 빈 카드는 숨긴다
                bool shown = i < offer.ChoiceCount;
                _choiceButtons[i].style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
                if (!shown) continue;

                (string title, string description) = offer.IsAugment
                    ? DescribeAugment(i == 0 ? offer.Augment0 : i == 1 ? offer.Augment1 : offer.Augment2)
                    : Describe(i == 0 ? offer.Choice0 : i == 1 ? offer.Choice1 : offer.Choice2);
                _choiceTitles[i].text = title;
                _choiceDescs[i].text = description;
            }
        }

        // 증강 설명: 첫 줄은 얻는 것, 둘째 줄(빨간색)은 잃는 것. 수치는 실제 적용 값(AugmentTuning)에서,
        // "발사 간격 ×2"처럼 계산해야 아는 표현 대신 "발사 속도 50% 감소"처럼 체감하는 말로 바꿔 보여 준다
        static (string title, string description) DescribeAugment(AugmentType type)
        {
            string key = $"augment.{type}";
            string gain = type switch
            {
                AugmentType.TwinBarrel => L10n.Get(key + ".gain", AugmentTuning.TwinShots),
                AugmentType.Overheat => L10n.Get(key + ".gain", Times(1f / AugmentTuning.OverheatInterval)),
                AugmentType.HeavyCaliber => L10n.Get(key + ".gain", AugmentTuning.HeavyStartLevel),
                AugmentType.Ricochet => L10n.Get(key + ".gain", L10n.Percent(AugmentTuning.RicochetBonus)),
                AugmentType.Overload => L10n.Get(key + ".gain", Times(AugmentTuning.OverloadEffect)),
                AugmentType.LevelFive => L10n.Get(key + ".gain", AugmentTuning.LevelFiveMaxLevel, Times(AugmentTuning.LevelFiveEffect)),
                AugmentType.Endurance => L10n.Get(key + ".gain", Times(AugmentTuning.EnduranceLifetime)),
                _ => L10n.Get(key + ".gain"),
            };
            string cost = type switch
            {
                AugmentType.TwinBarrel => L10n.Get("augment.cost.damage", L10n.Percent(1f - AugmentTuning.TwinDamage)),
                AugmentType.Overheat => L10n.Get("augment.cost.damage", L10n.Percent(1f - AugmentTuning.OverheatDamage)),
                AugmentType.HeavyCaliber => L10n.Get("augment.cost.firerate", L10n.Percent(1f - 1f / AugmentTuning.HeavyInterval)),
                AugmentType.Ricochet => L10n.Get("augment.cost.speed", L10n.Percent(1f - AugmentTuning.RicochetSpeed)),
                AugmentType.Overload => L10n.Get("augment.cost.firerate", L10n.Percent(1f - 1f / AugmentTuning.OverloadInterval)),
                AugmentType.ChainMerge => L10n.Get("augment.cost.damage", L10n.Percent(1f - AugmentTuning.ChainMergeBulletDamage)),
                AugmentType.LevelFive => L10n.Get(key + ".cost"),
                _ => L10n.Get("augment.cost.damage", L10n.Percent(1f - AugmentTuning.EnduranceDamage)),
            };
            return (L10n.Get(key + ".name"), $"{gain}\n<color=#FF8C8C>{cost}</color>");
        }

        // 2 → "2", 2.5 → "2.5"
        static string Times(float value) => value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

        // 이름·설명 문장은 문자열 표(upgrade.{종류}.name/desc)에, 수치는 실제 적용 값(UpgradeTuning)에서 가져온다
        static (string title, string description) Describe(UpgradeType type)
        {
            string amount = type switch
            {
                UpgradeType.FireRate => L10n.Percent(1f - UpgradeTuning.FireIntervalMultiplier),
                UpgradeType.Damage => L10n.Percent(UpgradeTuning.DamageBonus),
                UpgradeType.MoveSpeed => L10n.Percent(UpgradeTuning.MoveSpeedBonus),
                UpgradeType.BulletSpeed => L10n.Percent(UpgradeTuning.BulletSpeedBonus),
                UpgradeType.MaxHealth => UpgradeTuning.MaxHealthBonus.ToString("0"),
                UpgradeType.ExplosionRadius => L10n.Percent(UpgradeTuning.ExplosionRadiusBonus),
                UpgradeType.Magnet => L10n.Percent(UpgradeTuning.MagnetRadiusBonus),
                _ => L10n.Percent(UpgradeTuning.DurationBonus),
            };
            return (L10n.Get($"upgrade.{type}.name"), L10n.Get($"upgrade.{type}.desc", amount));
        }

        void ShowGameOver(GameState game, GameStats stats)
        {
            bool isGameOver = game.IsGameOver;
            if (isGameOver == _shownGameOver) return;
            _shownGameOver = isGameOver;

            _gameOver.style.display = isGameOver ? DisplayStyle.Flex : DisplayStyle.None;
            if (!isGameOver) return;

            // 같은 결과 화면을 쓰되, 버텨서 끝났으면 제목과 보너스만 다르게
            _gameOverTitle.text = L10n.Get(game.Cleared ? "gameover.clear" : "gameover.title");
            _finalText.text = L10n.Get("gameover.summary", FormatTime(Mathf.FloorToInt(stats.SurvivalTime)), stats.Kills);
            string bonus = _reward.ClearBonus > 0 ? "   " + L10n.Get("gameover.clearbonus", _reward.ClearBonus) : "";
            string best = _reward.NewBestTime || _reward.NewBestKills ? "   " + L10n.Get("gameover.newbest") : "";
            _rewardText.text = L10n.Get("gameover.reward", _reward.Coins, SaveSystem.Current.Coins) + bonus + best;
        }

        // 일시정지에서 로비로 나가도 지금까지 번 코인은 받는다 (게임 오버 화면에서 나갈 땐 이미 받았으므로 다시 주지 않음)
        void QuitRunToLobby()
        {
            if (_world != null && _world.IsCreated) _statsQuery.CompleteDependency(); // 처치 수는 잡(EnemyDeath)이 쓴다
            if (!_rewarded && _world != null && _world.IsCreated && _statsQuery.TryGetSingleton(out GameStats stats))
            {
                SaveSystem.AwardRun(stats, cleared: false);
                _rewarded = true;
            }
            GoToLobby();
        }

        public static string FormatTime(int totalSeconds) => $"{totalSeconds / 60:00}:{totalSeconds % 60:00}";

        // EntityManager 읽기/쓰기는 관련 잡을 알아서 끝낸 뒤 실행된다
        void SelectUpgrade(int index)
        {
            if (_world == null || !_world.IsCreated || !_offerQuery.TryGetSingletonEntity<LevelUpOffer>(out Entity entity)) return;

            LevelUpOffer offer = _world.EntityManager.GetComponentData<LevelUpOffer>(entity);
            if (!offer.Active || offer.Selected >= 0 || index >= offer.ChoiceCount) return;
            offer.Selected = index;
            _world.EntityManager.SetComponentData(entity, offer);
        }

        void ShowPause(bool paused)
        {
            if (paused == _shownPaused) return;
            _shownPaused = paused;
            _pause.style.display = paused ? DisplayStyle.Flex : DisplayStyle.None;
            if (paused) _settings.Refresh();
            // 닫을 때 설정을 저장한다 (슬라이더를 키보드 등으로 바꿔 손을 떼는 이벤트가 없었던 경우까지)
            else GameSettings.Save();
        }

        // 게임 오버·레벨업 선택 중에는 일시정지하지 않는다 (이미 멈춰 있고 각자의 화면이 떠 있음)
        void SetPaused(bool paused)
        {
            if (_world == null || !_world.IsCreated || !_gameQuery.TryGetSingletonEntity<GameState>(out Entity entity)) return;

            GameState game = _world.EntityManager.GetComponentData<GameState>(entity);
            if (game.IsGameOver || game.Paused == paused) return;
            if (paused && _offerQuery.TryGetSingleton(out LevelUpOffer offer) && offer.Active) return;
            game.Paused = paused;
            _world.EntityManager.SetComponentData(entity, game);
        }

        // 휴대폰에서 홈 버튼·전화 등으로 앱이 백그라운드로 가면 자동으로 일시정지 (돌아왔을 때 이미 죽어 있지 않게)
        void OnApplicationPause(bool pausing)
        {
            if (pausing) SetPaused(true);
        }

        void RequestRestart()
        {
            if (_world == null || !_world.IsCreated) return;

            Entity entity = _gameQuery.GetSingletonEntity();
            GameState game = _world.EntityManager.GetComponentData<GameState>(entity);
            game.RestartRequested = true;
            _world.EntityManager.SetComponentData(entity, game);
        }

        // 다시 하기는 씬 안에서 바로 초기화(빠름), 로비는 씬 이동
        static void GoToLobby() => SceneManager.LoadScene(SceneNames.Lobby);
    }
}

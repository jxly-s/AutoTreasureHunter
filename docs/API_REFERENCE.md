# AutoTreasureHunter — 国服 Dalamud API 15 精确签名参考

> 自动从本机 `XIVLauncherCN\addon\Hooks\dev` 与 NuGet 缓存提取，供实现时严格对照，避免使用过期 API。

## 1. 版本信息
- `Dalamud`: `15.0.4.3`
- `FFXIVClientStructs`: `7.58.1.9792`
- `Lumina.Excel`: `7.0.0.0`
- `ECommons`: `3.2.1.30`

## 2. Dalamud API 15 Services (`Dalamud.Plugin.Services`)
### `Dalamud.Plugin.Services.IPlayerState`
```csharp
Boolean IsLoaded { get;  }
String CharacterName { get;  }
UInt32 EntityId { get;  }
UInt64 ContentId { get;  }
RowRef<World> CurrentWorld { get;  }
RowRef<World> HomeWorld { get;  }
Sex Sex { get;  }
RowRef<Race> Race { get;  }
RowRef<Tribe> Tribe { get;  }
RowRef<ClassJob> ClassJob { get;  }
Int16 Level { get;  }
Boolean IsLevelSynced { get;  }
Int16 EffectiveLevel { get;  }
RowRef<GuardianDeity> GuardianDeity { get;  }
Byte BirthMonth { get;  }
Byte BirthDay { get;  }
RowRef<ClassJob> FirstClass { get;  }
RowRef<Town> StartTown { get;  }
Int32 BaseStrength { get;  }
Int32 BaseDexterity { get;  }
Int32 BaseVitality { get;  }
Int32 BaseIntelligence { get;  }
Int32 BaseMind { get;  }
Int32 BasePiety { get;  }
RowRef<GrandCompany> GrandCompany { get;  }
RowRef<Aetheryte> HomeAetheryte { get;  }
IReadOnlyList<RowRef<Aetheryte>> FavoriteAetherytes { get;  }
RowRef<Aetheryte> FreeAetheryte { get;  }
UInt32 BaseRestedExperience { get;  }
Int16 PlayerCommendations { get;  }
Byte DeliveryLevel { get;  }
MentorVersion MentorVersion { get;  }
Boolean IsMentor { get;  }
Boolean IsBattleMentor { get;  }
Boolean IsTradeMentor { get;  }
```

### `Dalamud.Plugin.Services.IClientState`
```csharp
ClientLanguage ClientLanguage { get;  }
UInt32 TerritoryType { get;  }
UInt32 MapId { get;  }
UInt32 Instance { get;  }
Boolean IsLoggedIn { get;  }
Boolean IsPvP { get;  }
Boolean IsPvPExcludingDen { get;  }
Boolean IsGPosing { get;  }
Boolean IsClientIdle(ref ConditionFlag blockingFlag);
Boolean IsClientIdle();
```

### `Dalamud.Plugin.Services.IObjectTable`
```csharp
IntPtr Address { get;  }
Int32 Length { get;  }
IPlayerCharacter LocalPlayer { get;  }
IEnumerable<IBattleChara> PlayerObjects { get;  }
IEnumerable<IGameObject> CharacterManagerObjects { get;  }
IEnumerable<IGameObject> ClientObjects { get;  }
IEnumerable<IGameObject> EventObjects { get;  }
IEnumerable<IGameObject> StandObjects { get;  }
IEnumerable<IGameObject> ReactionEventObjects { get;  }
IGameObject Item { get;  }
IGameObject SearchById(UInt64 gameObjectId);
IGameObject SearchByEntityId(UInt32 entityId);
IntPtr GetObjectAddress(Int32 index);
IGameObject CreateObjectReference(IntPtr address);
```

### `Dalamud.Plugin.Services.ICondition`
```csharp
Int32 MaxEntries { get;  }
IntPtr Address { get;  }
Boolean Item { get;  }
IReadOnlySet<ConditionFlag> AsReadOnlySet();
Boolean Any();
Boolean Any(ConditionFlag[] flags);
Boolean AnyExcept(ConditionFlag[] except);
Boolean OnlyAny(ConditionFlag[] other);
Boolean EqualTo(ConditionFlag[] other);
```

### `Dalamud.Plugin.Services.ITargetManager`
```csharp
IGameObject Target { get; set; }
IGameObject MouseOverTarget { get; set; }
IGameObject FocusTarget { get; set; }
IGameObject PreviousTarget { get; set; }
IGameObject SoftTarget { get; set; }
IGameObject GPoseTarget { get; set; }
IGameObject MouseOverNameplateTarget { get; set; }
```

### `Dalamud.Plugin.Services.IDataManager`
```csharp
ClientLanguage Language { get;  }
GameData GameData { get;  }
ExcelModule Excel { get;  }
Boolean HasModifiedGameDataFiles { get;  }
ExcelSheet<T> GetExcelSheet(Nullable<ClientLanguage> language, String name);
SubrowExcelSheet<T> GetSubrowExcelSheet(Nullable<ClientLanguage> language, String name);
FileResource GetFile(String path);
T GetFile(String path);
Task<T> GetFileAsync(String path, CancellationToken cancellationToken);
Boolean FileExists(String path);
```

### `Dalamud.Plugin.Services.ICommandManager`
```csharp
ReadOnlyDictionary<String, IReadOnlyCommandInfo> Commands { get;  }
Boolean ProcessCommand(String content);
Void DispatchCommand(String command, String argument, IReadOnlyCommandInfo info);
Boolean AddHandler(String command, CommandInfo info);
Boolean RemoveHandler(String command);
```

### `Dalamud.Plugin.Services.IGameGui`
```csharp
Boolean GameUiHidden { get;  }
UInt64 HoveredItem { get; set; }
HoveredAction HoveredAction { get;  }
Boolean OpenMapWithMapLink(MapLinkPayload mapLink);
Boolean OpenMapWithMapLink(UInt32 territory, UInt32 map, Vector3 worldPos);
Boolean WorldToScreen(Vector3 worldPos, ref Vector2 screenPos);
Boolean WorldToScreen(Vector3 worldPos, ref Vector2 screenPos, ref Boolean inView);
Boolean ScreenToWorld(Vector2 screenPos, ref Vector3 worldPos, Single rayDistance);
UIModulePtr GetUIModule();
AtkUnitBasePtr GetAddonByName(String name, Int32 index);
AtkUnitBasePtr GetAddonByName(ReadOnlySpan<Byte> name, Int32 index);
T* GetAddonByName(String name, Int32 index);
T* GetAddonByName(ReadOnlySpan<Byte> name, Int32 index);
AgentInterfacePtr GetAgentById(Int32 id);
AgentInterfacePtr FindAgentInterface(String addonName);
AgentInterfacePtr FindAgentInterface(ReadOnlySpan<Byte> addonName);
AgentInterfacePtr FindAgentInterface(AtkUnitBasePtr addon);
```

### `Dalamud.Plugin.Services.IFramework`
```csharp
DateTime LastUpdate { get;  }
DateTime LastUpdateUTC { get;  }
TimeSpan UpdateDelta { get;  }
Boolean IsInFrameworkUpdateThread { get;  }
Boolean IsFrameworkUnloading { get;  }
TaskFactory GetTaskFactory();
Task DelayTicks(Int64 numTicks, CancellationToken cancellationToken);
Task Run(Action action, CancellationToken cancellationToken);
Task<T> Run(Func<T> action, CancellationToken cancellationToken);
Task Run(Func<Task> action, CancellationToken cancellationToken);
Task<T> Run(Func<Task<T>> action, CancellationToken cancellationToken);
Task<T> RunOnFrameworkThread(Func<T> func);
Task RunOnFrameworkThread(Action action);
Task<T> RunOnFrameworkThread(Func<Task<T>> func);
Task RunOnFrameworkThread(Func<Task> func);
Task<T> RunOnTick(Func<T> func, TimeSpan delay, Int32 delayTicks, CancellationToken cancellationToken);
Task RunOnTick(Action action, TimeSpan delay, Int32 delayTicks, CancellationToken cancellationToken);
Task<T> RunOnTick(Func<Task<T>> func, TimeSpan delay, Int32 delayTicks, CancellationToken cancellationToken);
Task RunOnTick(Func<Task> func, TimeSpan delay, Int32 delayTicks, CancellationToken cancellationToken);
IDebouncer CreateDebouncer(TimeSpan delay, Action action);
```

### `Dalamud.Plugin.Services.IChatGui`
```csharp
UInt32 LastLinkedItemId { get;  }
Byte LastLinkedItemFlags { get;  }
IReadOnlyDictionary<ValueTuple<String, UInt32>, Action<UInt32, SeString>> RegisteredLinkHandlers { get;  }
DalamudLinkPayload AddChatLinkHandler(UInt32 commandId, Action<UInt32, SeString> commandAction);
Void RemoveChatLinkHandler(UInt32 commandId);
Void RemoveChatLinkHandler();
Void Print(XivChatEntry chat);
Void Print(String message, String messageTag, Nullable<UInt16> tagColor);
Void Print(SeString message, String messageTag, Nullable<UInt16> tagColor);
Void PrintError(String message, String messageTag, Nullable<UInt16> tagColor);
Void PrintError(SeString message, String messageTag, Nullable<UInt16> tagColor);
Void Print(ReadOnlySpan<Byte> message, String messageTag, Nullable<UInt16> tagColor);
Void PrintError(ReadOnlySpan<Byte> message, String messageTag, Nullable<UInt16> tagColor);
```

### `Dalamud.Plugin.Services.IToastGui`
```csharp
Void ShowNormal(String message, ToastOptions options);
Void ShowNormal(SeString message, ToastOptions options);
Void ShowQuest(String message, QuestToastOptions options);
Void ShowQuest(SeString message, QuestToastOptions options);
Void ShowError(String message);
Void ShowError(SeString message);
```

### `Dalamud.Plugin.Services.IPluginLog`
```csharp
ILogger Logger { get;  }
LogEventLevel MinimumLogLevel { get; set; }
Void Fatal(String messageTemplate, Object[] values);
Void Fatal(Exception exception, String messageTemplate, Object[] values);
Void Error(String messageTemplate, Object[] values);
Void Error(Exception exception, String messageTemplate, Object[] values);
Void Warning(String messageTemplate, Object[] values);
Void Warning(Exception exception, String messageTemplate, Object[] values);
Void Information(String messageTemplate, Object[] values);
Void Information(Exception exception, String messageTemplate, Object[] values);
Void Info(String messageTemplate, Object[] values);
Void Info(Exception exception, String messageTemplate, Object[] values);
Void Debug(String messageTemplate, Object[] values);
Void Debug(Exception exception, String messageTemplate, Object[] values);
Void Verbose(String messageTemplate, Object[] values);
Void Verbose(Exception exception, String messageTemplate, Object[] values);
Void Write(LogEventLevel level, Exception exception, String messageTemplate, Object[] values);
```

## 3. `Dalamud.Game.ClientState.Objects.Types` & `Enums`
### `Dalamud.Game.ClientState.Objects.Types.IGameObject`
```csharp
SeString Name { get;  }
UInt64 GameObjectId { get;  }
UInt32 EntityId { get;  }
UInt32 DataId { get;  }
ObjectKind ObjectKind { get;  }
Byte SubKind { get;  }
Boolean IsDead { get;  }
Boolean IsTargetable { get;  }
Vector3 Position { get;  }
UInt64 TargetObjectId { get;  }
Boolean IsValid();
```

### `Dalamud.Game.ClientState.Objects.Types.IBattleChara`
```csharp
StatusList StatusList { get;  }
Boolean IsCasting { get;  }
UInt32 CastActionId { get;  }
UInt64 CastTargetObjectId { get;  }
```

### `Dalamud.Game.ClientState.Conditions.ConditionFlag`
```csharp
static ConditionFlag Unconscious;
static ConditionFlag Mounted;
static ConditionFlag Mounted2;
static ConditionFlag Occupied;
static ConditionFlag InCombat;
static ConditionFlag Casting;
static ConditionFlag Occupied30;
static ConditionFlag OccupiedInEvent;
static ConditionFlag OccupiedInQuestEvent;
static ConditionFlag Occupied33;
static ConditionFlag BoundByDuty;
static ConditionFlag OccupiedInCutSceneEvent;
static ConditionFlag Occupied38;
static ConditionFlag Occupied39;
static ConditionFlag BetweenAreas;
static ConditionFlag Jumping;
static ConditionFlag OccupiedSummoningBell;
static ConditionFlag BetweenAreas51;
static ConditionFlag BoundByDuty56;
static ConditionFlag WatchingCutscene;
static ConditionFlag Jumping61;
static ConditionFlag PvPDisplayActive;
static ConditionFlag InFlight;
static ConditionFlag WatchingCutscene78;
static ConditionFlag Casting87;
static ConditionFlag RolePlaying;
static ConditionFlag BoundByDuty95;
```

## 4. `FFXIVClientStructs` 核心结构体
### `FFXIVClientStructs.FFXIV.Client.Game.InventoryManager`
```csharp
static InventoryManager* Instance();
InventoryContainer* GetInventoryContainer(InventoryType inventoryType);
InventoryItem* GetInventorySlot(InventoryType inventoryType, Int32 index);
Int32 GetInventoryItemCount(UInt32 itemId, Boolean isHq, Boolean checkEquipped, Boolean checkArmory, Int16 minCollectability);
Int32 MoveItemSlot(InventoryType srcContainer, UInt16 srcSlot, InventoryType dstContainer, UInt16 dstSlot, Boolean a6);
UInt32 GetEmptySlotsInBag();
```

### `FFXIVClientStructs.FFXIV.Client.Game.InventoryType`
```csharp
static InventoryType Inventory1;
static InventoryType Inventory2;
static InventoryType Inventory3;
static InventoryType Inventory4;
static InventoryType EquippedItems;
static InventoryType Crystals;
static InventoryType KeyItems;
static InventoryType ArmorySoulCrystal;
static InventoryType SaddleBag1;
static InventoryType SaddleBag2;
static InventoryType PremiumSaddleBag1;
static InventoryType PremiumSaddleBag2;
static InventoryType RetainerEquippedItems;
static InventoryType RetainerCrystals;
static InventoryType FreeCompanyCrystals;
```

### `FFXIVClientStructs.FFXIV.Client.Game.InventoryContainer`
```csharp
InventoryItem* Items;
InventoryType Type;
Int32 Size;
Boolean IsLoaded;
static Int32 StructSize;
InventoryContainerVirtualTable* VirtualTable;
static InventoryContainerVirtualTable* StaticVirtualTablePointer { get;  }
InventoryContainer* Dtor(Byte freeFlags);
Void SetInventoryType(InventoryType inventoryType);
Void Clear();
Int32 GetSize();
InventoryItem* GetInventorySlot(Int32 index);
```

### `FFXIVClientStructs.FFXIV.Client.Game.InventoryItem`
```csharp
InventoryType Container;
Int16 Slot;
UInt32 ItemId;
UInt16 LinkedItemSlot;
Int32 Quantity;
UInt16 SpiritbondOrCollectability;
UInt16 Condition;
ItemFlags Flags;
UInt32 GetBaseItemId();
UInt32 GetItemId();
Void SetItemId(UInt32 itemId, Boolean parseFlags);
UInt16 GetSlot();
Void SetSlot(UInt16 slot);
UInt32 GetQuantity();
Void SetQuantity(UInt32 quantity);
UInt16 GetSpiritbondOrCollectability();
Void SetSpiritbondOrCollectability(UInt16 value);
ItemFlags GetFlags();
Void SetFlags(ItemFlags flags);
Boolean IsHighQuality();
Void SetIsHighQuality(Boolean isHighQuality);
Byte GetConditionPercentage();
UInt16 GetCondition();
```

### `FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule`
```csharp
Int32 CurrentGearsetIndex;
Byte NumGearsets;
Span<GearsetEntry> Entries { get;  }
static RaptureGearsetModule* Instance();
GearsetEntry* GetGearset(Int32 gearsetId);
Boolean IsValidGearset(Int32 gearsetId);
Int32 EquipGearset(Int32 gearsetId, Byte glamourPlateId);
Int32 EquipGearsetInternal(Int32 gearsetId, Byte glamourPlateId);
```

### `FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule+GearsetEntry`
```csharp
Byte Id;
Byte ClassJob;
Int16 ItemLevel;
GearsetFlag Flags;
Span<Byte> Name { get;  }
String NameString { get; set; }
Span<UInt16> GlassesIds { get;  }
```

### `FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMap`
```csharp
UInt32 CurrentTerritoryId;
UInt32 CurrentMapId;
UInt32 SelectedMapId;
Byte TempMapMarkerCount;
Span<MapMarkerInfo> MapMarkers { get;  }
Span<TempMapMarker> TempMapMarkers { get;  }
Span<FlagMapMarker> FlagMapMarkers { get;  }
Span<MiniMapMarker> MiniMapMarkers { get;  }
Void SetFlagMapMarker(UInt32 territoryId, UInt32 mapId, Single x, Single y, UInt32 iconId);
Void OpenMapByMapId(UInt32 mapId, UInt32 territoryId, Boolean a4);
Void ResetMiniMapMarkers();
Void ResetMapMarkers();
Void CreateMapMarkers(Boolean omitAetherytes);
Void CreateMiniMapMarkers(Boolean omitAetherytes);
Void UpdateEventMapMarkers(StdVector<Pointer<MapMarkerData>>* markerPtrs);
Void SetFlagMapMarker(UInt32 territoryId, UInt32 mapId, Vector3 worldPosition, UInt32 iconId);
static AgentMap* Instance();
```

### `FFXIVClientStructs.FFXIV.Client.UI.Agent.FlagMapMarker`
```csharp
MapMarkerBase MapMarker;
UInt32 TerritoryId;
UInt32 MapId;
Single XFloat;
Single YFloat;
```

### `FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState`
```csharp
Boolean IsLoaded;
UInt64 ContentId;
Byte CurrentClassJobId;
Int16 CurrentLevel;
Byte GrandCompany;
UInt16 HomeAetheryteId;
Int16 PlayerCommendations;
static PlayerState* Instance();
Byte GetGrandCompanyRank();
```

### `FFXIVClientStructs.FFXIV.Client.Game.UI.UIState`
```csharp
PlayerState PlayerState;
Telepo Telepo;
Buddy Buddy;
PublicInstance PublicInstance;
InstanceContent InstanceContent;
static UIState* Instance();
static Boolean IsInstanceContentCompleted(UInt32 instanceContentId);
static Boolean IsInstanceContentUnlocked(UInt32 instanceContentId);
```

### `FFXIVClientStructs.FFXIV.Client.Game.UI.Buddy`
```csharp
CompanionInfo CompanionInfo;
PetInfo PetInfo;
DutyHelperInfo DutyHelperInfo;
static Int32 StructSize;
Span<BuddyMember> BattleBuddies { get;  }
```

### `FFXIVClientStructs.FFXIV.Client.Game.ActionManager`
```csharp
static ActionManager* Instance();
Boolean UseAction(ActionType actionType, UInt32 actionId, UInt64 targetId, UInt32 extraParam, UseActionMode mode, UInt32 comboRouteId, Boolean* outOptAreaTargeted);
Boolean UseActionLocation(ActionType actionType, UInt32 actionId, UInt64 targetId, Vector3* location, UInt32 extraParam, Byte a7);
UInt32 GetActionStatus(ActionType actionType, UInt32 actionId, UInt64 targetId, Boolean checkRecastActive, Boolean checkCastingActive, UInt32* outOptExtraInfo);
Single GetRecastTime(ActionType actionType, UInt32 actionId);
Single GetRecastTimeForGroup(Int32 recastGroupId);
Single GetRecastTimeElapsed(ActionType actionType, UInt32 actionId);
static UInt32 GetActionInRangeOrLoS(UInt32 actionId, GameObject* sourceObject, GameObject* targetObject);
static Boolean CanUseActionOnTarget(UInt32 actionId, GameObject* target);
```

### `FFXIVClientStructs.FFXIV.Client.Game.ActionType`
```csharp
static ActionType None;
static ActionType Action;
static ActionType Item;
static ActionType EventItem;
static ActionType EventAction;
static ActionType GeneralAction;
static ActionType BuddyAction;
static ActionType CraftAction;
static ActionType PetAction;
static ActionType Mount;
static ActionType PvPAction;
static ActionType ChocoboRaceItem;
static ActionType BgcArmyAction;
```

### `FFXIVClientStructs.FFXIV.Client.Game.UI.Telepo`
```csharp
StdVector<TeleportInfo> TeleportList;
Boolean ActiveTeleportRequest;
static Telepo* Instance();
Boolean Teleport(UInt32 aetheryteId, Byte subIndex);
StdVector<TeleportInfo>* UpdateAetheryteList();
UInt32 GetTeleportCost(Void* aetheryteRow, Int16 multiplier, Boolean favored, Boolean residentArea);
```

### `FFXIVClientStructs.FFXIV.Client.Game.Event.EventFramework`
```csharp
EventHandlerModule EventHandlerModule;
DirectorModule DirectorModule;
static EventFramework* Instance();
InstanceContentDirector* GetInstanceContentDirector();
EventHandler* GetEventHandlerById(UInt32 id);
EventHandler* GetEventHandlerById(UInt16 id);
InstanceContentDeepDungeon* GetInstanceContentDeepDungeon();
InstanceContentOceanFishing* GetInstanceContentOceanFishing();
```

### `FFXIVClientStructs.FFXIV.Client.Game.Event.Director`
```csharp
EventHandlerInfo* EventHandlerInfo;
UInt32 ContentId;
Byte ContentFlags;
Byte Sequence;
Utf8String Title;
Utf8String Objective;
Utf8String ReliefText;
Int64 DirectorStartTimestamp;
Int64 DirectorEndTimestamp;
StdVector<DirectorTodo> DirectorTodos;
UInt32 EventItemId;
static Int32 StructSize;
DirectorVirtualTable* VirtualTable;
StdSet<Pointer<GameObject>> EventObjects;
EventSceneModule* EventSceneModule;
EventHandlerInfo Info;
UInt32 IconId;
EventType EventType;
UInt32 EventParam;
GameObject* EventGameObject;
Int16 Scene;
GameObject* SceneGameObject;
SceneFlag SceneFlags;
LuaStatus LuaStatus;
ExcelSheetWaiter* CustomDefineSheetWaiter;
```

### `FFXIVClientStructs.FFXIV.Client.UI.AddonSelectYesno`
```csharp
AtkTextNode* PromptText;
AtkComponentButton* YesButton;
AtkComponentButton* NoButton;
AtkComponentButton* AtkComponentButton238;
AtkResNode* AtkResNode240;
AtkResNode* AtkResNode248;
AtkResNode* AtkResNode258;
AtkComponentButton* AtkComponentButton260;
AtkComponentButton* AtkComponentButton268;
AtkComponentButton* AtkComponentButton270;
AtkComponentHoldButton* AtkComponentHoldButton278;
AtkComponentHoldButton* AtkComponentHoldButton280;
AtkComponentHoldButton* AtkComponentHoldButton288;
AtkComponentCheckBox* ConfirmCheckBox;
AtkTextNode* AtkTextNode298;
AtkComponentBase* AtkComponentBase2A0;
AtkUnitBase AtkUnitBase;
AtkUldManager UldManager;
AtkWidgetAlignment WidgetAlignment;
AtkResNode* RootNode;
```

- **MISSING**: `FFXIVClientStructs.FFXIV.Client.UI.AddonLetterList`
- **MISSING**: `FFXIVClientStructs.FFXIV.Client.UI.AddonLetterViewer`
### `FFXIVClientStructs.FFXIV.Client.UI.AddonRepair`
```csharp
AtkTextNode* UnusedText1;
AtkTextNode* JobLevel;
AtkImageNode* JobIcon;
AtkTextNode* JobName;
AtkTextNode* UnusedText2;
AtkComponentDropDownList* Dropdown;
AtkComponentButton* RepairAllButton;
AtkResNode* HeaderContainer;
AtkTextNode* UnusedText3;
AtkTextNode* NothingToRepairText;
AtkComponentList* ItemList;
AtkUnitBase AtkUnitBase;
AtkUldManager UldManager;
AtkWidgetAlignment WidgetAlignment;
AtkResNode* RootNode;
AtkCollisionNode* WindowCollisionNode;
AtkCollisionNode* WindowHeaderCollisionNode;
AtkResNode* CursorTarget;
AtkResNode* FocusNode;
AtkResNode* ComponentFocusNode;
```

### `FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyLetter`
```csharp
UInt32 NumOfDeniedLetters;
Byte NumNewLetters;
Byte NumLettersFromFriends;
Byte NumLettersFromPurchases;
Byte NumLettersFromGameMasters;
Boolean HasLettersFromGameMasters;
Boolean HasLettersFromSupportDesk;
Span<Letter> Letters { get;  }
Boolean TakeAttachments(UInt32 letterIndex, Int32 attatchmentSlot);
Boolean DeleteLetter(UInt32 letterIndex);
static InfoProxyLetter* Instance();
```

## 5. `Lumina.Excel.Sheets` 核心数据表
### `Lumina.Excel.Sheets.Item`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
ReadOnlySeString Singular { get;  }
ReadOnlySeString Plural { get;  }
ReadOnlySeString Description { get;  }
ReadOnlySeString Name { get;  }
SByte Adjective { get;  }
SByte PossessivePronoun { get;  }
SByte StartsWithVowel { get;  }
SByte Unknown0 { get;  }
SByte Pronoun { get;  }
SByte Article { get;  }
UInt64 ModelMain { get;  }
UInt64 ModelSub { get;  }
UInt16 DamagePhys { get;  }
UInt16 DamageMag { get;  }
UInt16 Delayms { get;  }
UInt16 BlockRate { get;  }
UInt16 Block { get;  }
UInt16 DefensePhys { get;  }
UInt16 DefenseMag { get;  }
Collection<Int16> BaseParamValue { get;  }
Collection<Int16> BaseParamValueSpecial { get;  }
Byte LevelEquip { get;  }
Byte RequiredPvpRank { get;  }
RowRef<EquipRaceCategory> EquipRestriction { get;  }
RowRef<ClassJobCategory> ClassJobCategory { get;  }
RowRef<GrandCompany> GrandCompany { get;  }
RowRef<ItemSeries> ItemSeries { get;  }
Byte BaseParamModifier { get;  }
RowRef<ClassJob> ClassJobUse { get;  }
Byte Unknown2 { get;  }
Byte Unknown3 { get;  }
Collection<RowRef<BaseParam>> BaseParam { get;  }
```

### `Lumina.Excel.Sheets.TreasureSpot`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
UInt16 SubrowId { get;  }
Single MapOffsetX { get;  }
Single MapOffsetY { get;  }
RowRef<Level> Location { get;  }
```

### `Lumina.Excel.Sheets.TreasureHuntRank`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
UInt32 Icon { get;  }
RowRef<Item> ItemName { get;  }
RowRef<EventItem> KeyItemName { get;  }
RowRef<EventItem> InstanceMap { get;  }
UInt16 Unknown0 { get;  }
Byte Unknown1 { get;  }
Byte MaxPartySize { get;  }
Byte TreasureHuntTexture { get;  }
Boolean Unknown2 { get;  }
```

### `Lumina.Excel.Sheets.Level`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
Single X { get;  }
Single Y { get;  }
Single Z { get;  }
Single Yaw { get;  }
Single Radius { get;  }
RowRef Object { get;  }
RowRef EventId { get;  }
RowRef<Map> Map { get;  }
RowRef<TerritoryType> Territory { get;  }
Byte Type { get;  }
```

### `Lumina.Excel.Sheets.TerritoryType`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
ReadOnlySeString Name { get;  }
ReadOnlySeString Bg { get;  }
RowRef<ArrayEventHandler> ArrayEventHandler { get;  }
Int32 PlaceNameRegionIcon { get;  }
Int32 PlaceNameIcon { get;  }
RowRef<Aetheryte> Aetheryte { get;  }
Int32 FixedTime { get;  }
RowRef<PlaceName> PlaceNameRegion { get;  }
RowRef<PlaceName> PlaceNameZone { get;  }
RowRef<PlaceName> PlaceName { get;  }
RowRef<Map> Map { get;  }
RowRef<ContentFinderCondition> ContentFinderCondition { get;  }
RowRef BGM { get;  }
RowRef<QuestBattle> QuestBattle { get;  }
UInt16 Resident { get;  }
RowRef<NotoriousMonsterTerritory> NotoriousMonsterTerritory { get;  }
Byte BattalionMode { get;  }
RowRef<LoadingImage> LoadingImage { get;  }
Byte ExclusiveType { get;  }
RowRef<TerritoryIntendedUse> TerritoryIntendedUse { get;  }
RowRef<WeatherRate> WeatherRate { get;  }
Byte Unknown1 { get;  }
RowRef<ExVersion> ExVersion { get;  }
Byte Unknown2 { get;  }
SubrowRef<ZoneSharedGroup> ZoneSharedGroup { get;  }
RowRef<AetherCurrentCompFlgSet> AetherCurrentCompFlgSet { get;  }
RowRef<MountSpeed> MountSpeed { get;  }
RowRef<IndividualWeather> IndividualWeather { get;  }
SByte AchievementIndex { get;  }
Boolean Unknown6 { get;  }
Boolean Unknown7 { get;  }
Boolean PCSearch { get;  }
```

### `Lumina.Excel.Sheets.Aetheryte`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
ReadOnlySeString Singular { get;  }
ReadOnlySeString Plural { get;  }
SByte Adjective { get;  }
SByte PossessivePronoun { get;  }
SByte StartsWithVowel { get;  }
SByte Unknown0 { get;  }
SByte Pronoun { get;  }
SByte Article { get;  }
ReadOnlySeString Unknown1 { get;  }
Collection<RowRef<Level>> Level { get;  }
RowRef<Quest> RequiredQuest { get;  }
RowRef<PlaceName> PlaceName { get;  }
RowRef<PlaceName> AethernetName { get;  }
RowRef<TerritoryType> Territory { get;  }
RowRef<Map> Map { get;  }
Int16 AetherstreamX { get;  }
Int16 AetherstreamY { get;  }
Byte Unknown2 { get;  }
Byte AethernetGroup { get;  }
Byte Order { get;  }
Boolean IsAetheryte { get;  }
Boolean Invisible { get;  }
```

### `Lumina.Excel.Sheets.Map`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
ReadOnlySeString Id { get;  }
UInt32 DiscoveryFlag { get;  }
UInt16 MapMarkerRange { get;  }
UInt16 SizeFactor { get;  }
RowRef<PlaceName> PlaceNameRegion { get;  }
RowRef<PlaceName> PlaceName { get;  }
RowRef<PlaceName> PlaceNameSub { get;  }
RowRef<TerritoryType> TerritoryType { get;  }
Int16 OffsetX { get;  }
Int16 OffsetY { get;  }
Int16 DiscoveryIndex { get;  }
RowRef<MapCondition> MapCondition { get;  }
Byte PriorityCategoryUI { get;  }
Byte PriorityUI { get;  }
RowRef<MapType> MapType { get;  }
Byte Unknown2 { get;  }
SubrowRef<MapReplace> MapReplace { get;  }
SByte MapIndex { get;  }
Boolean DiscoveryArrayByte { get;  }
Boolean IsEvent { get;  }
Boolean Unknown1 { get;  }
```

### `Lumina.Excel.Sheets.ContentFinderCondition`
```csharp
ExcelPage ExcelPage { get;  }
UInt32 RowOffset { get;  }
UInt32 RowId { get;  }
ReadOnlySeString Name { get;  }
ReadOnlySeString NameShort { get;  }
Boolean LevelingRoulette { get;  }
Boolean HighLevelRoulette { get;  }
Boolean MSQRoulette { get;  }
Boolean GuildHestRoulette { get;  }
Boolean ExpertRoulette { get;  }
Boolean TrialRoulette { get;  }
Boolean DailyFrontlineChallenge { get;  }
Boolean LevelCapRoulette { get;  }
Boolean MentorRoulette { get;  }
Boolean Unknown0 { get;  }
Boolean Unknown1 { get;  }
Boolean Unknown2 { get;  }
Boolean Unknown3 { get;  }
Boolean Unknown4 { get;  }
Boolean AllianceRoulette { get;  }
Boolean FeastTeamRoulette { get;  }
Boolean NormalRaidRoulette { get;  }
Boolean Unknown5 { get;  }
Boolean Unknown6 { get;  }
Boolean Unknown7 { get;  }
Boolean Unknown8 { get;  }
Boolean Unknown9 { get;  }
Boolean Unknown10 { get;  }
Boolean Unknown11 { get;  }
Boolean Unknown12 { get;  }
Boolean Unknown13 { get;  }
Boolean Unknown14 { get;  }
Boolean Unknown15 { get;  }
Boolean Unknown16 { get;  }
Boolean Unknown17 { get;  }
```

## 6. `ECommons` 核心类型
### `ECommons.ECommonsMain`
```csharp
static Boolean ReducedLogging;
static Object Instance { get;  }
static UInt32 InstanceUniqueId { get;  }
static Boolean Disposed { get;  }
static IntPtr* MainWindowHandle { get;  }
static Void Init(IDalamudPluginInterface pluginInterface, Object instance, Module[] modules);
static Void CheckForObfuscation();
static Void Dispose();
```

### `ECommons.Module`
```csharp
Int32 value__;
static Module All;
static Module DalamudReflector;
static Module ObjectFunctions;
static Module ObjectLife;
static Module SplatoonAPI;
static Module VfxTracking;
```

### `ECommons.DalamudServices.Svc`
```csharp
static IAddonLifecycle AddonLifecycle { get;  }
static IDalamudPluginInterface PluginInterface { get;  }
static IChatGui Chat { get;  }
static IClientState ClientState { get;  }
static ICommandManager Commands { get;  }
static ICondition Condition { get;  }
static IDataManager Data { get;  }
static IFramework Framework { get;  }
static IGameGui GameGui { get;  }
static IObjectTable Objects { get;  }
static IPlayerState PlayerState { get;  }
static IPluginLog Log { get;  }
static ISigScanner SigScanner { get;  }
static ITargetManager Targets { get;  }
static IToastGui Toasts { get;  }
```

### `ECommons.Automation.Callback`
```csharp
static AtkValue ZeroAtkValue;
static Void InstallHook();
static Void UninstallHook();
static Void FireRaw(AtkUnitBase* Base, Int32 valueCount, AtkValue* values, Byte updateState);
static Void Fire(AtkUnitBase* Base, Boolean updateState, Object[] values);
static List<String> DecodeValues(Int32 cnt, AtkValue* values);
static String DecodeValue(AtkValue a);
```

### `ECommons.GenericHelpers`
```csharp
static Boolean IsAddonReady(AtkUnitBase* Addon);
static Boolean IsAddonReady(AtkComponentNode* Addon);
static Boolean IsScreenReady();
static Boolean TryGetAddonByName(String Addon, ref T* AddonPtr);
static Boolean IsKeyPressed(Int32 key);
static Boolean IsKeyPressed(LimitedKeys key);
static Boolean IsKeyPressed(IEnumerable<LimitedKeys> keys);
static Boolean IsKeyPressed(IEnumerable<Int32> keys);
static Boolean IsOccupied();
static Boolean IsKeyPressed(Keys key);
static Boolean IsKeyPressed(IEnumerable<Keys> keys);
```

### `ECommons.EzIpcManager.EzIPC`
```csharp
static EzIPCDisposalToken[] Init(Object instance, String prefix, SafeWrapper safeWrapper);
static EzIPCDisposalToken[] Init(Type staticType, String prefix, SafeWrapper safeWrapper);
static MethodInfo FindIpcProvider(Int32 numGenericArgs);
static MethodInfo FindIpcSubscriber(Int32 numGenericArgs);
```

## 7. `Dalamud.Bindings.ImGui` 命名空间与常用类型
- `ImGui` class exists: `True`
- `ImGui.Begin` params: `(ImU8String, ref Boolean, ImGuiWindowFlags) | (ImU8String, ImGuiWindowFlags)`
- `ImGui.Checkbox` params: `(ImU8String, ref Boolean)`

## 8. 本机已安装国服插件 IPC 摘要（参考）
### `vnavmesh` (`1.2.3.15`)
```text
vnavmesh.Customizations
vnavmesh.dll
vnavmesh.pdb
```

### `Lifestream` (`2.6.0.15`)
```text
Lifestream.AtkReaders
Lifestream.CSExtensions
Lifestream.Data
Lifestream.dll
Lifestream.Enums
Lifestream.Game
Lifestream.GUI
Lifestream.GUI.Windows
Lifestream.IPC
Lifestream.IPC.WotsitEntry
Lifestream.IPC.WotsitEntryGenerator
Lifestream.Movement
Lifestream.Paissa
Lifestream.Paissa.PaissaUtils
Lifestream.pdb
Lifestream.Schedulers
Lifestream.Services
Lifestream.Systems
Lifestream.Systems.Custom
Lifestream.Systems.Legacy
Lifestream.Systems.Residential
Lifestream.Tasks
Lifestream.Tasks.CosmicExploration
Lifestream.Tasks.CrossDC
Lifestream.Tasks.CrossWorld
Lifestream.Tasks.Login
Lifestream.Tasks.SameWorld
Lifestream.Tasks.Shortcuts
Lifestream.Tasks.Utility
Lifestream.Utils
```

### `BossModReborn` (`7.5.8.19`)
```text
BossMod.ActionTargets
BossMod.ActionTweaksConfigh
BossMod.ActionTweaksConfigT
BossMod.Actor
BossMod.ActorEnumeration
BossMod.AI.AIDistanceThresholdsRenderer
BossMod.AI.AIFollowSlotRenderer
BossMod.Angle
BossMod.ArcList
BossMod.AST
BossMod.Autorotation
BossMod.Autorotation.DefaultOffRenderer
BossMod.Autorotation.DefaultOnRenderer
BossMod.Autorotation.JsonPlanConverter
BossMod.Autorotation.JsonPresetConverter
BossMod.Autorotation.MiscAI
BossMod.Autorotation.OffensiveStrategyRenderer
BossMod.Autorotation.PlanPresetConverter
BossMod.Autorotation.PlanTemplates
BossMod.Autorotation.StrategyContext
BossMod.Autorotation.TargetingRenderer
BossMod.Autorotation.Utility
BossMod.BackgroundWriteStream
BossMod.BLM
BossMod.BLU
BossMod.BossModuleInfo
BossMod.BossModuleInfo.Maturity
BossMod.BRD
BossMod.BST
BossMod.ClassShared
BossMod.Color
BossMod.ColumnPlannerTrack
BossMod.Components
BossMod.Components.GenericWildCharge
BossMod.Components.InverseWildCharge
BossMod.Components.SimpleProtean
BossMod.Data
BossMod.Dawntrail
BossMod.Dawntrail.Advanced.Ad01MerchantsTale.Ad013LoneSwordmaster
BossMod.Dawntrail.Advanced.Ad01TheMerchantsTale.Ad011PariofPlenty
```


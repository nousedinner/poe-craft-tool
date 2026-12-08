using ShiKe.Tools.Craft;
using ShiKe.Tools.Clicker;
using ShiKe.Tools.KeyLoop;
using ShiKe.Tools.Potion;
using ShiKe.Services;
using ShiKe.Tools.Hideout;
using ShiKe.Tools.Settings;
using ShiKe.Host;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Xml.Linq;
using System.Text;

// 重定向日志与控制台使用同一编码，不能由 Windows 当前代码页决定中文用例名称。
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (args is ["--measure-performance", var outputPath])
{
    WithTempDirectory(directory => CraftPerformanceProbe.Run(outputPath, directory, RunInSta));
    return 0;
}

var tests = new (string Name, Action Run)[]
{
    ("性能回归 剪贴板同文与旧规范化逐字等价", CraftLoopChecks.SnapshotComparisonPreservesOriginalTextEquivalence),
    ("性能回归 显式词缀块边界与候选顺序", ItemParsingChecks.ExplicitBlockBoundariesKeepCandidateOrder),
    ("性能回归 延后写报告保持停表时间与采样顺序", CraftRunChecks.DelayedReportKeepsStopTimeAndSampleOrder),
    ("性能回归 清理期间连续撤销只认领最后一次启动", () => WithTempDirectory(CraftAuditFixChecks.WakeCoalescesPendingRequestsDuringCleanup)),
    ("B1 地图模式登记与策略快照兼容旧编号", MapGoalChecks.MapRegistrationAndSnapshotKeepLegacyModeValues),
    ("B1 地图预设策略往返与旧预设默认值", MapGoalChecks.MapPresetRoundTripsStrategiesAndDefaultsLegacy),
    ("B1 地图预设拒绝非法策略字段", MapGoalChecks.MapPresetRejectsInvalidStrategyFields),
    ("B1 地图坐标逐项缺失提示", MapStorageChecks.MapCoordinatesNameEachMissingSlot),
    ("B2 地图坐标仅要求当前策略通货", MapStorageChecks.MapCoordinatesRequireOnlyStrategyCurrencies),
    ("阶段1 地图草稿全保存路径与重启恢复", UiArchitectureChecks.MapDraftsSurviveAllSavePathsAndRestart),
    ("阶段1 装备地图与运行预设快照独立", MapGoalChecks.MapConfigurationKeepsGearAndMapSnapshotsIndependent),
    ("阶段1 地图语义校验不阻塞装备", MapGoalChecks.MapValidationRejectsIncompleteGroupsWithoutBlockingGear),
    ("阶段1 B2地图及装备迁移并记录丢弃组数", MapGoalChecks.MapPresetMigratesLegacyB2AndLogsDiscardedGearGroups),
    ("阶段1b 无mode的B2预设按组和策略判定且不污染另一段", MapGoalChecks.LegacyB2PresetsWithoutModeChooseTheirOwnSection),
    ("阶段1b 地图rules保留装备根字段而地图预设只应用地图", MapGoalChecks.MapRulesKeepRootGearWhilePresetsApplyOnlyMap),
    ("阶段1b 单通货运行快照与预设计数固定主1次0", MapGoalChecks.SingleSnapshotsAndPresetsUseEffectiveHitCounts),
    ("阶段1 预设仅应用存在的当前模式段", MapGoalChecks.MapPresetAppliesOnlyPresentCurrentSection),
    ("阶段1 实际启动按段选择崇高且装备接受地图草稿", UiArchitectureChecks.CraftToolStartsWithCurrentSectionExaltAndGearBesideMapDraft),
    ("B1 地图模式和策略存储往返", () => WithTempDirectory(MapStorageChecks.MapModeAndStrategyRoundTripThroughStorage)),
    ("B1 地图存储拒绝坏字段并保护原件", () => WithTempDirectory(MapStorageChecks.MapStorageRejectsInvalidFieldsWithoutOverwriting)),
    ("B1 地图工具无页面读写策略和预设", UiArchitectureChecks.MapToolLoadsAndSavesStrategiesWithoutPage),
    ("B1 地图目标组内AND组外OR和缺失属性", MapGoalChecks.MapGoalUsesAndWithinGroupsAndOrBetweenGroups),
    ("B1 地图全局排除覆盖两组同时命中", MapGoalChecks.MapGoalGlobalExclusionsOverrideBothSuccessfulGroups),
    ("阶段2 地图缓存目标与完整判定等价", MapGoalChecks.MapFinalRulesMatchFullGoalsAcrossCachedAndLiveTargets),
    ("B1 地图启动按序零选币零点击停止", () => WithTempDirectory(MapFlowChecks.MapStartupStopsInOrderWithoutSelectingOrClicking)),
    ("兼容 地图识别提示定位字段并阻止继续输入", () => WithTempDirectory(MapFlowChecks.MapReadFailuresExplainTheFieldAndStopFurtherInput)),
    ("兼容 繁体带符号词缀地图达到前后缀上限即停", () => WithTempDirectory(MapFlowChecks.TraditionalDecoratedFullMapUsesSharedAffixCounts)),
    ("B1 梦魇点金及白图混沌策略启动拦截", () => WithTempDirectory(MapFlowChecks.MapNightmareRejectsAlchAndNormalChaosAtStartup)),
    ("B1 白图点金后连续崇高两次补满", () => WithTempDirectory(MapFlowChecks.MapAlchWhiteFillsTwoExalts)),
    ("B1 点金未达标严格重铸点金循环", () => WithTempDirectory(MapFlowChecks.MapAlchMissUsesOnlyScourAndAlch)),
    ("B1 点金策略首次崇高破坏目标回滚", () => WithTempDirectory(MapFlowChecks.MapAlchFirstExaltBreakRollsBack)),
    ("B1 点金策略第二次崇高破坏目标回滚", () => WithTempDirectory(MapFlowChecks.MapAlchSecondExaltBreakRollsBack)),
    ("B1 满六条地图跳过崇高", () => WithTempDirectory(MapFlowChecks.MapFullMapsSkipExaltForBothStrategies)),
    ("地图崇高后新增仅限稀有后缀应确认第五条到第六条", () => WithTempDirectory(MapFlowChecks.MapExaltConfirmsAnAddedRareOnlySuffix)),
    ("B1 关闭崇高达标即完成", () => WithTempDirectory(MapFlowChecks.MapUseExaltFalseCompletesAtFourAffixes)),
    ("B1 混沌策略白图点金连续混沌再补满", () => WithTempDirectory(MapFlowChecks.MapChaosWhiteLoopsAndFillsWithoutScouring)),
    ("B1 混沌策略崇高破坏目标仅回混沌", () => WithTempDirectory(MapFlowChecks.MapChaosBrokenExaltAlwaysReturnsToChaos)),
    ("B1 梦魇混沌达标不点崇高", () => WithTempDirectory(MapFlowChecks.MapNightmareChaosCompletesWithoutAnyExalt)),
    ("B1 新版梦魇尾注继续按原通货许可洗图", () => WithTempDirectory(MapFlowChecks.MapNewNightmareRestrictionKeepsCurrencyRules)),
    ("B1 地图流程使用分组目标和属性缺失语义", () => WithTempDirectory(MapFlowChecks.MapGroupedGoalsAndMissingPropertiesControlFlow)),
    ("B1 地图首组词缀目标达标即停", () => WithTempDirectory(MapFlowChecks.MapFirstGroupAffixGoalStopsAfterAlch)),
    ("B1 装备排除不影响地图", () => WithTempDirectory(MapFlowChecks.MapIgnoresEquipmentExclusions)),
    ("B1 全局排除按当前地图策略回滚", () => WithTempDirectory(MapFlowChecks.MapGlobalExclusionForcesTheSelectedRollback)),
    ("B1 地图每一步先检查当前允许通货", () => WithTempDirectory(MapFlowChecks.MapEveryCurrencyChecksCurrentPermissionsBeforeSelecting)),
    ("B1 崇高同文保护命中并停止补点", () => WithTempDirectory(MapFlowChecks.MapExaltUnchangedPreservesMatchAndStopsWithoutReclick)),
    ("B1 崇高空读停止并提示手动取用", () => WithTempDirectory(MapFlowChecks.MapExaltEmptyReadStopsWithManualTakeHint)),
    ("B1 崇高转换被拒停止且不回滚", () => WithTempDirectory(MapFlowChecks.MapExaltRejectedTransitionStopsWithoutRollback)),
    ("B1 地图目标日志保留证据且不逐轮刷屏", () => WithTempDirectory(MapFlowChecks.MapGoalLogsContainEvidenceWithoutLoggingEveryMiss)),
    ("整包洗地图坐标按列展开并区分单张", MapBatchChecks.BackpackUsesBothCornersAndKeepsSingleDefault),
    ("整包洗地图逐格复用新快照和本格输入", () => WithTempDirectory(MapBatchChecks.ReadsAndWashesEachSlotInOrder)),
    ("整包洗地图只存已完成地图并一次提示", () => WithTempDirectory(MapBatchChecks.StashesOnlyCompletedMaps)),
    ("整包洗地图满词缀的特殊后缀地图跳过崇高并继续存仓", () => WithTempDirectory(MapBatchChecks.FullRareOnlyMapsStashWithoutExaltAndContinue)),
    ("整包洗地图遇到新版通货尾注按底材判定并继续扫描", () => WithTempDirectory(MapBatchChecks.GenericCurrencyRestrictionSkipsUnknownBaseAndContinuesToNightmare)),
    ("整包洗地图存仓或通货结果不明即停止", () => WithTempDirectory(MapBatchChecks.StopsWhenTransferOrCurrencyResultIsUnconfirmed)),
    ("整包洗地图校验启动窗口、存仓前台与剪贴板", () => WithTempDirectory(MapBatchChecks.StopsOnLostForegroundOrBrokenClipboard)),
    ("整包洗地图最后一格取消不误报且单张不存仓", () => WithTempDirectory(MapBatchChecks.LastSlotCancellationAndSingleModeDoNotStash)),
    ("Phase A 地图解析事实与属性隔离", ItemParsingChecks.MapProfileParsesFactsAndKeepsPropertiesOutOfAffixes),
    ("Phase A 地图英文数值与装备选档边界", ItemParsingChecks.MapEnglishDecimalsAndProfileBoundary),
    ("兼容 简繁英地图字段及通货限制", ItemParsingChecks.LocalizedMapFieldsAndRestrictionsShareFacts),
    ("A2 十一份真实地图样本事实验收", ItemParsingChecks.MapRealSamplesParseExpectedFacts),
    ("A2 新版梦魇通货尾注与旧版显式名单兼容", ItemParsingChecks.MapGenericCurrencyRestrictionUsesNightmareBaseAndRespectsExplicitList),
    ("A2 梦魇底材头部兼容简繁英客户端", ItemParsingChecks.MapNightmareHeaderWorksAcrossClientLanguages),
    ("地图仅限稀有后缀的名称和正文只能命中一次", ItemParsingChecks.RareOnlyMapSuffixMatchesAsOneAffix),
    ("A2 真实地图元数据隔离两种匹配视图", ItemParsingChecks.MapRealSamplesExcludeMetadataFromBothMatchViews),
    ("A2 真实地图元数据规则误命中回归", ItemParsingChecks.MapRealSamplesDoNotMatchMetadataRules),
    ("Phase A 装备解析和判定黄金差分", ItemParsingChecks.EquipmentParsingAndGoalsMatchBaseline),
    ("Phase A 五流程黄金轨迹差分", () => WithTempDirectory(CraftFlowChecks.GoalMapGoldenTrajectories)),
    ("Phase A 目标组内AND组外OR及属性缺失", CraftLoopChecks.GoalPropertiesAndGroupsRespectAndOrAndMissingValues),
    ("Phase A 全局排除覆盖全部目标组", CraftLoopChecks.GoalExclusionsOverrideEveryGroup),
    ("Phase A 候选组内唯一消费与跨组复用", CraftLoopChecks.GoalCandidatesAreConsumedOncePerGroupAndReusableAcrossGroups),
    ("Phase A 目标校验与纯属性组", CraftLoopChecks.GoalValidationAcceptsPropertiesAndRejectsInvalidGroups),
    ("Phase A 旧编辑字段与目标快照拷贝", CraftLoopChecks.GoalSnapshotAndLegacyEditorKeepAnIndependentFirstGroup),
    ("Phase A 终检与旧计数参考差分", CraftLoopChecks.GoalFinalRulesAgreeWithLegacyCountOracle),
    ("阶段2 运行快照缓存目标且编辑规则即时生效", CraftLoopChecks.RunSnapshotsCacheGoalsWhileLiveRulesFollowEdits),
    ("Phase A 分组存储拒绝坏字段并兼容旧草稿", () => WithTempDirectory(ItemParsingChecks.GoalStorageRejectsMalformedGroupsAndKeepsLegacyDrafts)),
    ("阶段1 存储只检查结构且启动再检查当前模式", () => WithTempDirectory(ItemParsingChecks.GoalStorageChecksTheSelectedMode)),
    ("Phase A 工具和预设完整拷贝目标组", UiArchitectureChecks.GoalGroupsSurviveToolStoragePresetAndLegacyEditing),
    ("Phase A AffixProgression双模式参数矩阵", CraftLoopChecks.FlowAffixProgressionMatchesMode2AndMode3ParameterMatrices),
    ("Phase A 稀有度准备权限矩阵", CraftLoopChecks.FlowRarityPrepRespectsPermissions),
    ("Phase A 富豪未达标到崇高达标完成", () => WithTempDirectory(CraftFlowChecks.RegalMissContinuesToExaltAndCompletes)),
    ("Phase A 富豪与崇高均未达标才重铸", () => WithTempDirectory(CraftFlowChecks.RegalAndExaltMissReturnToScouring)),
    ("工具必须明确声明唯一的运行或纯页面能力", LifecycleDeclarationChecks.RegistrationRequiresExactlyOneLifecycleDeclaration),
    ("未知生命周期不能默认放行运行设置或更新", LifecycleDeclarationChecks.UndeclaredLifecyclesFailClosedEvenWithoutRegistry),
    ("新工具ID不能覆盖旧配置字段", LifecycleDeclarationChecks.LegacySettingsNamesCannotBeUsedAsToolIds),
    ("配置修正仅在实际告知后确认", LifecycleDeclarationChecks.ConfigurationWarningRequiresActualPresentation),
    ("越界延迟确认前保留原配置且运行值受限", ConfigurationReviewChecks.DelayNormalizationWaitsForAcknowledgement),
    ("设置门禁明确指出正在运行的工具", ConfigurationReviewChecks.SettingsGateNamesActiveTools),
    ("Release默认日志故障通道可观测且恢复摘要保持", DiagnosticFailureChecks.DefaultFailureReporterIsObservableInReleaseAndRecoveryRemainsIntact),
    ("日志故障通知有界限频且观察者失败隔离", DiagnosticFailureChecks.FailureNotificationsAreBoundedThrottledAndObserverSafe),
    ("日志故障回调不持有状态锁", DiagnosticFailureChecks.FailureCallbacksRunOutsideTheStateLock),
    ("前台诊断背压不持有身份锁", ForegroundPerformanceChecks.DiagnosticBackpressureDoesNotHoldForegroundIdentityLock),
    ("慢诊断后的前台允许结果重新确认", ForegroundPerformanceChecks.ForegroundIsRecheckedAfterSlowSuccessfulFallbackDiagnostics),
    ("前台诊断回调异常不改变拒绝条件", ForegroundPerformanceChecks.DiagnosticCallbackFailureCannotChangeForegroundDecision),
    ("更新说明声明版本必须匹配当前程序", ReleaseNotesChecks.ContentVersionMustMatchExecutable),
    ("更新说明纯文本规范化与长度边界", ReleaseNotesChecks.ContentIsBoundedNormalizedPlainText),
    ("更新说明读取失败不传播且释放资源", ReleaseNotesChecks.ReadFailuresAreNonFatalAndStreamsAreDisposed),
    ("仅成功自动更新允许显示说明", ReleaseNotesChecks.DisplayGateRequiresCommittedAutomaticUpdate),
    ("更新说明真实显示后只提示一次", ReleaseNotesChecks.DisplayStatePreventsReentryAndConsumesOnlyRenderedWindow),
    ("更新说明并发请求只允许一个窗口", ReleaseNotesChecks.ConcurrentDisplayRequestsHaveOnlyOneWinner),
    ("历史更新公告按三段版本号排序并保留正文", ReleaseNotesChecks.HistorySortsNumericallyAndPreservesBody),
    ("历史更新公告拒绝非法版本、重复版本和无效正文", ReleaseNotesChecks.HistoryRejectsInvalidEntries),
    ("历史更新公告要求当前版本及一致正文", ReleaseNotesChecks.HistoryRequiresCurrentVersionAndBody),
    ("当前程序包含有效的内置更新说明", () =>
    {
        if (string.IsNullOrWhiteSpace(ShiKe.Services.Updates.ReleaseNotesContent.Read()))
            throw new InvalidOperationException("当前EXE缺少有效更新说明资源");
    }),
    ("预先取消不访问剪贴板", ClipboardPerformanceChecks.CancelledRequestsDoNotOpenClipboard),
    ("剪贴板优化保留重试预算与结果", ClipboardPerformanceChecks.RetryBudgetAndResultsStayUnchanged),
    ("剪贴板取消和异常均可靠关闭", ClipboardPerformanceChecks.CancellationAndFailureAlwaysCloseOpenedClipboard),
    ("剪贴板重试等待可取消且不再尝试", ClipboardPerformanceChecks.CancellationInterruptsWaitWithoutAnotherAttempt),
    ("剪贴板接受无所有者的新写入并拒绝旧序号", ClipboardPerformanceChecks.ClipboardRequiresANewWrite),
    ("保持 Shift 时才尝试备用复制，成功后本轮沿用", ClipboardPerformanceChecks.CopyFallbackRequiresShiftAndFreshSuccess),
    ("隐藏状态不投递且可见状态合并为最新值", UiPerformanceChecks.DispatcherCoalescesLatestState),
    ("前台身份缓存仍逐次复核当前窗口", ForegroundPerformanceChecks.CachedIdentityStillChecksEveryForegroundSnapshot),
    ("进程退出复用及等待失败不沿用旧身份", ForegroundPerformanceChecks.ReusedPidAndFailedWaitNeverReuseOldPermission),
    ("前台身份查询期间切换窗口即拒绝", ForegroundPerformanceChecks.QueryAndFinalSnapshotRacesAreRejected),
    ("权限回退查询不得建立不可靠缓存", ForegroundPerformanceChecks.PermissionFallbackNeverCreatesAnIdentityCache),
    ("前台窗口缺失查询失败或目标变更清理身份", ForegroundPerformanceChecks.MissingWindowQueryFailureAndTargetChangesClearIdentity),
    ("前台检测释放与查询并发保持句柄有效", ForegroundPerformanceChecks.ConcurrentDisposeCannotCloseAHandleDuringItsQuery),
    ("并发目标变更使已完成身份缓存失效", ForegroundPerformanceChecks.ConcurrentTargetChangeInvalidatesTheCompletedIdentity),
    ("批量日志保留并发顺序UTF8且释放文件", DiagnosticPerformanceChecks.ConcurrentBatchesPreserveOrderUtf8AndReleaseFile),
    ("短暂日志背压保留顺序且停止能唤醒等待者", DiagnosticPerformanceChecks.TransientCapacityWaitPreservesLinesAndShutdownWakesProducer),
    ("慢盘满队列限时丢弃并记录恢复摘要", DiagnosticPerformanceChecks.StalledWriterBoundsProducerWaitAndCountsDrops),
    ("日志写入轮转并只保留上一份", DiagnosticPerformanceChecks.WriteRotatesAtThresholdAndKeepsOnlyPreviousLog),
    ("日志文件失败计数且后续写入可恢复", DiagnosticPerformanceChecks.FileFailureIsCountedAndLaterWritesRecover),
    ("日志只读占用导致轮转失败后可恢复", DiagnosticPerformanceChecks.ClearFailureFromLockOrReadOnlyCanRecover),
    ("日志关闭排空且不重新启动", DiagnosticPerformanceChecks.ShutdownDrainsAndNeverRestarts),
    ("日志刷新超时不丢后续队列", DiagnosticPerformanceChecks.FlushTimeoutRetainsNormalQueuedMessages),
    ("未使用日志时关闭不创建文件或线程", DiagnosticPerformanceChecks.UnusedOwnerDoesNotCreateWorkerOrFiles),
    ("日志单生产者突发保留全部消息", DiagnosticPerformanceChecks.SingleProducerBurstPreservesAllMessages),
    ("业务核心独立于桌面且版本身份保持", ArchitectureBoundaryChecks.CoreIsIndependentOfDesktop),
    ("新工具自动接入热键设置与失败回滚", ToolCapabilityChecks.RegisteredToolJoinsHotkeySettingsAndRollback),
    ("新工具运行与关闭完成参与设置和更新保护", ToolCapabilityChecks.RegisteredRuntimeProtectsSettingsAndUpdateExit),
    ("辅助配置保存通过能力声明接入", ToolCapabilityChecks.AuxiliaryStateIsAnExplicitCapability),
    ("仅含新工具分节的配置按声明识别且不迁移", ToolCapabilityChecks.RegisteredOnlySectionLoadsWithoutMigration),
    ("新工具首次单独保存后重启仍保留原配置", ToolCapabilityChecks.FirstNewToolSectionSurvivesHostReload),
    ("新工具损坏分节拒绝读取和覆盖", ToolCapabilityChecks.MalformedRegisteredSectionCannotBeOverwritten),
    ("无界面配置预设与只读关闭保持", UiArchitectureChecks.Run),
    ("装备名参与匹配但不计入词缀数", ItemNameMatchesWithoutIncreasingAffixCount),
    ("一条显式词缀准确计数", OneExplicitAffixIsCounted),
    ("实机弓样本识别为一条基础物理前缀", RealBowSampleIsOnePhysicalPrefix),
    ("Mode3 稀有弓样本识别为主2次1", RealMode3RareBowMatchesTwoPrimaryOneSecondary),
    ("两条显式词缀准确计数", TwoExplicitAffixesAreCounted),
    ("插槽开头的保留效用词缀参与匹配", ItemParsingChecks.SocketAffixIsMatched),
    ("元数据字段边界不会吞掉词缀正文或装备名", ItemParsingChecks.MetadataRequiresFieldBoundary),
    ("繁体元数据不会造成主次或排除误命中", ItemParsingChecks.TraditionalMetadataIsFiltered),
    ("简繁英文显式词缀头准确计数", ItemParsingChecks.ExplicitHeadersAreCounted),
    ("兼容 装备星团地图共用简繁英词缀分类", ItemParsingChecks.AllItemClassesShareAffixParsingAcrossLanguages),
    ("非显式词缀头不能因包含前后缀字样被计数", ItemParsingChecks.OtherHeadersAreNotCounted),
    ("繁体词缀头正文和装备名不会重复命中", ItemParsingChecks.TraditionalAffixIsConsumedOnce),
    ("繁体物品剪贴板头通过读取门禁", ItemParsingChecks.TraditionalClipboardHeadersAreAccepted),
    ("简繁英文稀有度与中文冒号兼容", ItemParsingChecks.RarityFormatsAreParsed),
    ("繁体样本贯通Mode3判定和通货转换", ItemParsingChecks.TraditionalCurrencyFlow),
    ("繁体插槽词缀保持排除优先", ItemParsingChecks.TraditionalExclusionTakesPriority),
    ("庄园工艺道具只按名称建立匹配语料", HarvestChecks.CurrencyItemsMatchByNameOnly),
    ("庄园工艺道具按名称前缀识别", HarvestChecks.CurrencyNamePrefixHits),
    ("庄园工艺道具正文不参与匹配也不误触发排除", HarvestChecks.CurrencyDescriptionsDoNotPolluteMatching),
    ("庄园工艺洗装备沿用原有词缀规则", HarvestChecks.EquipmentParsingStaysUnchanged),
    ("庄园工艺命中时能说明命中了哪一句", HarvestChecks.StaffMatchesDictatorThroughAffixHeader),
    ("庄园工艺启动要求独立的工艺区域与工艺按钮坐标", HarvestChecks.HarvestCoordinatesRequireBench),
    ("庄园工艺沿用可配置命中数且不显示通货", HarvestChecks.HarvestRulesUseConfiguredHits),
    ("庄园工艺模式可以通过rules.json存储校验", HarvestChecks.HarvestModeRoundTripsThroughStorage),
    ("庄园工艺命中即停止转换", HarvestLoopChecks.MatchedItemStopsLoop),
    ("庄园工艺首份结果建立比较基线", HarvestLoopChecks.FirstResultEstablishesBaseline),
    ("庄园工艺复制失败立即停止", HarvestLoopChecks.CopyFailureStopsImmediately),
    ("庄园工艺取消后不再转换", HarvestLoopChecks.CancellationStopsBeforeNextConversion),
    ("庄园工艺交替结果依次成为比较基线", HarvestLoopChecks.DifferentResultsBecomeTheNextBaseline),
    ("庄园工艺通货不可能命中时第一次就停", HarvestLoopChecks.CurrencyWithImpossibleHitCountStopsAfterFirstConversion),
    ("庄园工艺通货名称命中次池时正常成功", HarvestLoopChecks.CurrencyNameMatchingSecondaryRuleSucceeds),
    ("庄园工艺循环复用Core判定并复制工艺区域", HarvestAsyncUsesAreaSlotAndLoop),
    ("括号说明行不参与匹配", ParentheticalNotesAreIgnored),
    ("同一显式词缀在同一池内不重复计数", OneAffixCannotSatisfyTwoRulesInSamePool),
    ("魔法名称与显式正文不会重复计算同一词缀", MagicNameDoesNotDuplicateExplicitAffix),
    ("同一候选不能同时计入主次池", OneCandidateCannotSatisfyPrimaryAndSecondary),
    ("重叠关键词命中不受规则与候选顺序影响", AffixAllocationChecks.OverlappingRulesAreIndependentOfOrder),
    ("多个重叠关键词可重新分配候选", AffixAllocationChecks.ReassignmentSupportsOverlappingChains),
    ("次池可重排主池候选但不得减少主命中", AffixAllocationChecks.SecondaryCanMovePrimaryWithoutDroppingIt),
    ("主池优先不按需求数量截断", AffixAllocationChecks.PrimaryPriorityIsNotCappedByRequiredCount),
    ("合理分配保留名字后备并禁止词缀重复", AffixAllocationChecks.NamesRemainFallbackWithoutDuplicatingModifiers),
    ("4096种主次匹配关系与穷举参考答案一致", AffixAllocationChecks.AllSmallGraphsAgreeWithIndependentOracle),
    ("三个词缀池禁止重复规则", DuplicateRuleAcrossPoolsIsRejected),
    ("未知模式与负数量拒绝且单通货要求目标", CraftRejectsInvalidRuleBounds),
    ("旧设置迁移保留原始备份", LegacySettingsMigrationKeepsOriginalBackup),
    ("仅 Hideout 分节不会被误迁移", HideoutOnlySectionIsRecognized),
    ("分节更新不会丢失其他设置", SectionUpdatePreservesOtherSections),
    ("缺少数据文件仍使用正常默认值", MissingDataFilesRemainSupported),
    ("损坏设置不迁移也不覆盖", DamagedSettingsAreNotOverwritten),
    ("药剂槽位支持旧布尔值和现行对象", LegacyAndCurrentPotionSlotsLoad),
    ("错误坐标不返回部分结果也不覆盖", InvalidCoordinatesAreNotOverwritten),
    ("损坏规则和预设不覆盖并兼容字典词缀", InvalidRulesAndPresetsAreProtected),
    ("文件占用和只读保存失败保留原件", InaccessibleFilesRemainIntact),
    ("坐标保存失败保留录制状态供重试", CoordinateSaveFailureCanRetry),
    ("删除预设只影响选中原件且失败可重试", PresetDeletionPreservesOtherData),
    ("整组清空坐标失败保留原件与录制状态", CoordinateBatchClearIsAtomic),
    ("抽屉标识不能重复或为空", ToolRegistryRejectsInvalidIdentity),
    ("整组序列化失败不写入任何分节", ToolSettingsPersistenceRejectsPartialData),
    ("多工具状态独立保存且全局活动标记准确", ToolStatusesRemainIndependent),
    ("预设名称限制在预设目录内", PresetNamesStayInsidePresetDirectory),
    ("坐标读取失败不保存零坐标", CursorReadFailureDoesNotSaveZeroCoordinate),
    ("Craft 和 Hideout 设置可由统一生命周期加载", ToolSettingsAreLoaded),
    ("Craft 设置保存后可完整往返加载", CraftSettingsRoundTrip),
    ("Clicker 设置保存后可完整往返加载", ClickerSettingsRoundTrip),
    ("Clicker 声明独立 Toggle 和 Hold 热键", ClickerDeclaresBothHotkeys),
    ("未锁定目标提醒保留静默条件并限制频率", MissingTargetReminderChecks.ReminderOnlyShowsForMissingTargetAndRespectsCooldown),
    ("连点两个热键共用轻提醒且不启动输入", MissingTargetReminderChecks.ClickerHotkeysShareLightReminderWithoutStarting),
    ("按键循环拒绝热键只显示非激活轻提醒", MissingTargetReminderChecks.KeyLoopHotkeyUsesLightReminderWithoutStarting),
    ("KeyLoop 设置兼容新旧延时字段", KeyLoopSettingsRoundTrip),
    ("KeyLoop 启动前校验槽位", KeyLoopValidatesEnabledSlots),
    ("延时解析拒绝非有限数且保留区域小数格式", UiAuditFixChecks.DelayParsingRejectsNonFinite),
    ("非法延时保存可处理且保留原配置", UiAuditFixChecks.StorageRejectsNonFiniteWithoutChangingFile),
    ("小键盘数字捕获注册与保存不混同顶排数字", UiAuditFixChecks.NumPadCaptureAndSettingsKeepIdentity),
    ("合成按键不启动或释放物理按住连点", InputAuditFixChecks.InjectedHoldEventsDoNotStartOrRelease),
    ("物理按住热键保留修饰键和前台契约", InputAuditFixChecks.PhysicalHoldRetainsModifiersAndForegroundBehavior),
    ("回城文字输入中失焦取消且不自动续写", InputAuditFixChecks.HideoutStopsWhenForegroundLeavesDuringText),
    ("回城前后Enter与等待后的文字均检查前台", InputAuditFixChecks.HideoutChecksForegroundBeforeBothEnters),
    ("回城取消和输入失败仍释放已按下的键", InputAuditFixChecks.HideoutCancellationAndInputFailureReleaseKeys),
    ("回城关闭取消无需UI续体仍释放Enter", InputAuditFixChecks.HideoutReleasesEnterWithoutUiContinuation),
    ("正常回城保留原输入顺序和等待", InputAuditFixChecks.HideoutPreservesSequenceAndTiming),
    ("洗装等待后失焦不得发送点击或复制", InputAuditFixChecks.CraftSendBoundaryRejectsForegroundLossAfterWaiting),
    ("洗装等待后取消不得发送点击或复制", InputAuditFixChecks.CraftSendBoundaryRejectsCancellationAfterWaiting),
    ("洗装发送门禁保留准备与发送顺序", InputAuditFixChecks.CraftSendBoundaryPreservesPreparationAndSendOrder),
    ("连点取消前门禁和失焦暂停保留鼠标释放", InputAuditFixChecks.ClickerSendBoundaryPreservesCancellationAndRelease),
    ("一次性按键失去目标前台直接停止", InputAuditFixChecks.OneShotTapsReturnWhenTargetIsNotForeground),
    ("扫描码保留普通键与小键盘键", InputAuditFixChecks.KeyboardScanDescriptionsPreserveOrdinaryAndNumpadKeys),
    ("方向导航和Win键保留扩展扫描码身份", InputAuditFixChecks.KeyboardScanDescriptionsDistinguishExtendedKeys),
    ("鼠标侧键解析不污染键盘键语义", MouseHotkeyChecks.MouseKeysParseWithoutPollutingKeyboardKeys),
    ("鼠标侧键热键按触发器判冲突", MouseHotkeyChecks.MouseHotkeysConflictByTrigger),
    ("合成鼠标事件不触发侧键热键", MouseHotkeyChecks.InjectedMouseEventsDoNotDispatch),
    ("物理侧键切换单次且按住松开即停", MouseHotkeyChecks.PhysicalMouseToggleAndHold),
    ("侧键发送编码与按键循环槽位放行", MouseHotkeyChecks.MouseButtonEncodingAndKeyLoopSlots),
    ("设置页与槽位均捕获鼠标侧键", MouseHotkeyChecks.SettingsPageCapturesMouseButtons),
    ("按键循环槽位键与全局热键互相判冲突", MouseHotkeyChecks.KeyLoopSlotKeysConflictWithHotkeys),
    ("循环与药剂槽双向检查冲突且允许解除旧冲突", KeyLoopAndPotionShareSlotConflicts),
    ("按键循环侧键槽位可启动并派发原始键名", MouseHotkeyChecks.KeyLoopEngineRunsMouseSlot),
    ("裸侧键与组合侧键同时派发", MouseHotkeyChecks.OverlappingModifierCombosBothDispatch),
    ("侧键按住松开必需修饰键立即停止", MouseHotkeyChecks.MouseHoldStopsWhenRequiredModifierReleased),
    ("同一侧键上的切换与按住可共存", MouseHotkeyChecks.HoldAndToggleCanShareOneMouseButton),
    ("连点旧轮错误不影响快速重启", ClickerAuditFixChecks.OldWorkerFailureDoesNotAffectRestartedRun),
    ("连点待运行取消源在停止时回收", ClickerAuditFixChecks.PendingRunSourcesAreReleased),
    ("连点停止容忍取消源已被工作任务释放", ClickerAuditFixChecks.DisposedCancellationSnapshotIsHarmless),
    ("连点紧急原因不受宿主令牌重置影响", ClickerAuditFixChecks.EmergencyReasonSurvivesHostReset),
    ("连点清理中重启不发送旧轮事件", ClickerAuditFixChecks.RestartDuringCleanupSkipsStaleEvents),
    ("连点同轮迟到的运行消息不能覆盖停止", ClickerAuditFixChecks.SameRunLateRunningStatusDoesNotReplaceStop),
    ("按键循环紧急停止不受宿主令牌重置影响", KeyLoopAuditFixChecks.EmergencyStopSurvivesHostTokenReset),
    ("按键循环同轮迟到进度不能覆盖停止", KeyLoopAuditFixChecks.SameRunLateProgressDoesNotReplaceStop),
    ("按键循环迟到启动消息不能覆盖工作失败", KeyLoopAuditFixChecks.ForcedLateStartDoesNotReplaceWorkerFailure),
    ("旧槽位异常不影响快速重启的新运行", KeyLoopAuditFixChecks.OldWorkerCannotFailRestartedRun),
    ("取消其他槽位时重启不会发布旧错误或停止状态", KeyLoopAuditFixChecks.RestartDuringOtherSlotCancellationSkipsOldError),
    ("停止取消列表容忍已结束槽位释放令牌", KeyLoopAuditFixChecks.StopToleratesWorkerDisposingCollectedSource),
    ("槽位接手前停止仍释放该轮取消源", KeyLoopAuditFixChecks.StopBeforeWorkerStartsReleasesSources),
    ("其他工具运行时拒绝开始槽位录制", KeyLoopAuditFixChecks.SlotCaptureRefusesWhileOtherToolRuns),
    ("槽位录制恢复失败必须从返回值报出", KeyLoopAuditFixChecks.SlotCaptureReportsRestoreIssues),
    ("槽位录制恢复异常保留重试机会", KeyLoopAuditFixChecks.SlotCaptureKeepsRetryWhenRestoreThrows),
    ("洗装认领后停止不得开始输入", CraftAuditFixChecks.StopAfterClaimDoesNotBeginInput),
    ("洗装成功状态中重启不发布旧轮成功事件", CraftAuditFixChecks.RestartFromSuccessStatusSuppressesOldSuccessEvent),
    ("洗装快速重启隔离活动和排队运行快照", CraftAuditFixChecks.RapidRestartKeepsActiveAndPendingSnapshotsSeparate),
    ("洗装停止可取消等待旧任务清理的重启", CraftAuditFixChecks.StopCancelsRestartQueuedBehindCleanup),
    ("洗装正常异常和取消均结束停止键轮询", CraftAuditFixChecks.PollingEndsOnSuccessExceptionAndCancellation),
    ("Mode3增幅排除命中不能进入富豪", CraftAuditFixChecks.Mode3ExcludedAugmentationNeverAdvancesToRegal),
    ("Hideout 命令设置可完整往返", HideoutCommandRoundTrip),
    ("Mode3 改造阶段判定矩阵", Mode3AlterationDecisionMatrix),
    ("零词缀 Mode2 改造决策保持一条增幅、两条终检", CraftLoopChecks.Mode2DecisionMatrixKeepsContracts),
    ("Mode2部分命中和排除结果保持当前改造阶段", CraftLoopChecks.Mode2PartialAndExcludedResultsStayInSamePhase),
    ("Mode2仅一条真实命中进入增幅", CraftLoopChecks.Mode2OneModifierMovesToAugmentation),
    ("Mode2 改造超过两条显式词缀时停止推进", CraftLoopChecks.Mode2UnsupportedCountStopsWithoutNextRoll),
    ("Mode2停止后不执行下一次改造", CraftLoopChecks.Mode2CancelledBeforeReadDoesNotRoll),
    ("Mode2复制中取消不误报成功", CraftLoopChecks.Mode2CancelledAfterReadDoesNotReportSuccess),
    ("Mode2复制异常不追加通货操作", CraftLoopChecks.Mode2CopyFailureDoesNotRetryCurrency),
    ("独立分裂标记与破碎词缀头均识别破碎", CraftLoopChecks.FracturedMarkersIdentifyTheItem),
    ("破碎蓝装改造首份变化仍立即确认", () => WithTempDirectory(CraftFlowChecks.FracturedAlterationAcceptsFirstChangedCopy)),
    ("Mode2 破碎词缀占用真实词缀位", CraftLoopChecks.Mode2FracturedAffixesControlAugmentation),
    ("英文破碎头计入显式词缀", CraftLoopChecks.EnglishFracturedAffixesCountAsExplicit),
    ("破碎改造同文快速判定守卫", CraftLoopChecks.CanAcceptUnchangedAlterationGuards),
    ("所有模式统一计入破碎词缀", CraftFlowChecks.AllModesCountFracturedAffixes),
    ("快捷改造增幅保持同一Shift会话", Mode2ShortcutChecks.AlterationAugmentationKeepsOneShiftSession),
    ("快捷改造两词缀完成不误用增幅", Mode2ShortcutChecks.TwoAffixesFinishWithoutAugmentation),
    ("快捷重铸点金跳过白装并保持会话", Mode2ShortcutChecks.ScouringAlchemySkipsWhiteAndKeepsSession),
    ("快捷重铸失败不继续点金", Mode2ShortcutChecks.ScouringFailureBlocksAlchemy),
    ("快捷增幅失败不追加改造", Mode2ShortcutChecks.AugmentationFailureBlocksNextAlteration),
    ("配对通货取消不推进也不误报成功", Mode2ShortcutChecks.CancelledPairDoesNotAdvanceOrReportSuccess),
    ("提前停止不选币或建立Shift会话", Mode2ShortcutChecks.CancelledBeforeSessionDoesNotSelectCurrency),
    ("快捷点击释放Alt后仅Ctrl+C复制", Mode2ShortcutChecks.AltClickReleasesBeforeCtrlCCopy),
    ("Alt准备时取消仍释放且不点击", Mode2ShortcutChecks.CancelledAltSettleDoesNotClickAndAlwaysReleases),
    ("快捷Alt或鼠标输入失败仍释放Alt", Mode2ShortcutChecks.AltInputFailureAlwaysReleases),
    ("Ctrl+C按键失败仅清理C和Ctrl", Mode2ShortcutChecks.CtrlCUsesOnlyControlAndCAndCleansFailures),
    ("备用 Ctrl+Alt+C 保持 Shift 并在失败时释放 Alt", Mode2ShortcutChecks.AltCopyReleasesOnlyItsOwnModifiers),
    ("快捷Mode2坐标收紧且其他模式保持", Mode2ShortcutChecks.CoordinateRequirementsKeepOtherModes),
    ("正式时序保留原滑条范围", Mode2ShortcutChecks.FormalTimingKeepsOriginalDelayRange),
    ("正式页面保留已确认的布局与文字", FormalReleaseChecks.PresentationKeepsAcceptedMarkup),
    ("等待有效复制时不跳过判定或使用下一通货", FormalReleaseChecks.PendingCopyDoesNotAdvanceCurrency),
    ("物品快照保留原文并复用解析对象", CraftLoopChecks.SnapshotKeepsOriginalTextAndReusesParsedObject),
    ("物品快照比较保留完整字段变化", CraftLoopChecks.SnapshotChangeComparisonPreservesCompleteFields),
    ("新复制和新运行的物品快照相互独立", CraftLoopChecks.SnapshotsAreIndependentAcrossCopies),
    ("正式版默认固定已实测稳健时序", CraftRunChecks.FormalTimingDefaultsToBalanced),
    ("正式稳健时序保留首次等待与同步门禁", CraftRunChecks.FormalTimingKeepsDelayAndSafetyBudget),
    ("正式时序不新增设置字段", CraftRunChecks.FormalTimingDoesNotAddSavedSettings),
    ("完整循环计时包含点击复制与匹配", CraftRunChecks.CompleteCycleIncludesClickCopyAndMatching),
    ("破碎改造相同结果完成判定但不确认消耗", CraftRunChecks.UnchangedResultIsMatchedWithoutClaimingCurrencyUse),
    ("剪贴板读取与拒绝复制分开计数", CraftRunChecks.ReadsAndRejectedCopiesAreDifferentCounters),
    ("测速扣除前台等待且停止后不继续计时", CraftRunChecks.ForegroundPauseIsExcludedAndStopIsStable),
    ("仅转换确认和取消点击不计为完成匹配", CraftRunChecks.TransitionOnlyAndCancelledClicksDoNotBecomeMatchedCycles),
    ("测速保留最近原文和独立计时样本", CraftRunChecks.TraceRetainsLatestItemAndSeparateTimingSamples),
    ("测速报告真实保存且写入失败不妨碍停止", CraftRunChecks.ReportsAreSavedAndWriteFailureDoesNotThrow),
    ("运行报告轮转保留十份且重试被占用旧文件", () => WithTempDirectory(CraftRunChecks.ReportsKeepNewestAndRetryLockedFiles)),
    ("Mode3 蜕变产物进入魔法阶段判定", Mode3TransmutationDecisionMatrix),
    ("Mode3 增幅达标后必须进入富豪", Mode3AugmentationAlwaysProceedsToRegal),
    ("Mode3 启动稀有度判定矩阵", Mode3StartDecisionMatrix),
    ("Mode3 只记录两词缀未达阈值样本", Mode3DiagnosticCapturePolicy),
    ("单通货和庄园只重试复制且使用各自坐标", () => WithTempDirectory(CraftFlowChecks.SingleAndHarvestRetryCopyWithoutRepeatingClick)),
    ("停机诊断连续同文在错误事件前落盘", () => WithTempDirectory(CraftFlowChecks.StopDiagnosticsCapturesSameTextBeforeError)),
    ("停机诊断跳过命中、稀有度不符和空复制", () => WithTempDirectory(CraftFlowChecks.StopDiagnosticsSkipsOtherOutcomes)),
    ("启动基线与庄园空复制各有提示和预算日志", () => WithTempDirectory(CraftFlowChecks.CopyFailuresDistinguishBaselineAndHarvest)),
    ("洗词缀运行错误共用提示且引擎日志保留完整异常", () => WithTempDirectory(CraftFlowChecks.FailureMessagesKeepFullExceptionsInEngineLog)),
    ("洗词缀成功提示与报告使用通货使用次数", () => WithTempDirectory(CraftFlowChecks.SuccessMessageUsesUseCount)),
    ("首次合格变化在第十一读仍归原击", () => WithTempDirectory(CraftFlowChecks.EleventhReadConfirmsWithoutReclick)),
    ("各模式步骤空读夹同文后用原动作恢复", () => WithTempDirectory(CraftFlowChecks.EveryStepRecoversWithItsOwnInput)),
    ("全同文在第十窗软停", () => WithTempDirectory(CraftFlowChecks.ConstantTextStopsOnTheTenthWindow)),
    ("崇高同文按十窗软停并提示检查槽位，迟到加一归原击", () => WithTempDirectory(CraftFlowChecks.ExaltWithUnknownCapacityKeepsRecovery)),
    ("单通货启动零点击拦不适用稀有度", () => WithTempDirectory(CraftFlowChecks.SingleStartupRejectsInapplicableCurrencyWithoutClick)),
    ("第十击有合格变化仍优先命中", () => WithTempDirectory(CraftFlowChecks.LastPermittedWindowCanStillMatch)),
    ("补点前复查保护命中并拒绝异常", () => WithTempDirectory(CraftFlowChecks.RecoveryRecheckPreventsAnExtraClick)),
    ("一份有效同文只够诊断不够补点", () => WithTempDirectory(CraftFlowChecks.OneFreshSameCopyDoesNotQualify)),
    ("崇高复查多两条显式词缀拒绝补点", () => WithTempDirectory(CraftFlowChecks.ExaltRecheckRejectsTwoAddedAffixes)),
    ("恢复提示后停键或失焦不排入输入", () => WithTempDirectory(CraftFlowChecks.StopAtRecoveryNoticeQueuesNoInput)),
    ("恢复发送边界核对 F6 与窗口身份", () => WithTempDirectory(CraftFlowChecks.RecoverySendBoundaryStopsOnF6OrWindowChange)),
    ("原观察窗失焦后可确认变化但不可补点", () => WithTempDirectory(CraftFlowChecks.OriginalWindowPauseDoesNotAllowSupplement)),
    ("首读与报告写入失败保持原动作次数", () => WithTempDirectory(CraftFlowChecks.FirstReadAndReportWriteFailureKeepActionCounts)),
    ("Mode2 完整洗装流程保持 Shift 和备用复制", () => WithTempDirectory(CraftFlowChecks.Mode2ReusesAltCopyDuringShift)),
    ("词缀证据统计全部属性头且破碎计入", CraftLoopChecks.AffixEvidenceCountsAllHeadersIncludingFractured),
    ("零词缀转换保留 A/B 证据和严格数量门禁", CraftLoopChecks.TransitionReasonsDistinguishMissingHeadersAndCountMismatch),
    ("零词缀 Mode3 无属性头蜕变进入改造并拒绝旧写入", () => WithTempDirectory(dir => CraftFlowChecks.TransmutationAcceptsMagicZero(dir, hasHeaders: false))),
    ("零词缀 Mode3 只有基底和附魔头的蜕变进入改造", () => WithTempDirectory(dir => CraftFlowChecks.TransmutationAcceptsMagicZero(dir, hasHeaders: true))),
    ("零词缀 Mode3 补点前蜕变确认归原击", () => WithTempDirectory(dir => CraftFlowChecks.TransmutationAcceptsMagicZero(dir, hasHeaders: false, late: true))),
    ("零词缀 Mode3 蜕变超过两条时停止", () => WithTempDirectory(CraftFlowChecks.Mode3RejectsOverfullTransmutation)),
    ("词缀证据 A 类增幅标题缺失提示补丁原因", () => WithTempDirectory(CraftFlowChecks.AugmentationReportsMissingAffixTitles)),
    ("词缀证据 B 类增幅失败跨空读和回读保留", () => WithTempDirectory(CraftFlowChecks.AugmentationKeepsUnrecognizedHeaderEvidenceThroughRetries)),
    ("零词缀 Mode2 无属性头基线允许启动", () => WithTempDirectory(dir => CraftFlowChecks.Mode2AcceptsMagicZeroBaseline(dir, hasHeaders: false))),
    ("零词缀 Mode2 基底附魔头基线允许启动", () => WithTempDirectory(dir => CraftFlowChecks.Mode2AcceptsMagicZeroBaseline(dir, hasHeaders: true))),
    ("零词缀 Mode2 第三次无头改造后停止", () => WithTempDirectory(dir => CraftFlowChecks.AlterationStopsAfterThreeZeroResults(dir, CraftMode.AltAug))),
    ("零词缀 Mode2 第三次仅基底附魔头改造后停止", () => WithTempDirectory(dir => CraftFlowChecks.AlterationStopsAfterThreeZeroResults(dir, CraftMode.AltAug, hasImplicitHeaders: true))),
    ("零词缀 Mode3 第三次仅基底附魔头改造后停止", () => WithTempDirectory(dir => CraftFlowChecks.AlterationStopsAfterThreeZeroResults(dir, CraftMode.AltAugRegal))),
    ("零词缀 Mode2 仅累计已确认变化并在非零或排除时重置", () => WithTempDirectory(dir => CraftFlowChecks.ZeroAffixStreakCountsOnlyConfirmedChanges(dir, CraftMode.AltAug))),
    ("零词缀 Mode3 仅累计已确认变化并在非零或排除时重置", () => WithTempDirectory(dir => CraftFlowChecks.ZeroAffixStreakCountsOnlyConfirmedChanges(dir, CraftMode.AltAugRegal))),
    ("零词缀魔法基线可在重铸补点前复查", () => WithTempDirectory(CraftFlowChecks.ScouringRechecksMagicZeroBaseline)),
    ("破碎改造同文提前收窗且仍按 10 窗停止", () => WithTempDirectory(CraftFlowChecks.FracturedAlterationClosesWindowEarlyButKeepsTenWindowStop)),
    ("破碎改造同文收窗后复查接住晚到变化", () => WithTempDirectory(CraftFlowChecks.FracturedAlterationRecheckAcceptsLateChange)),
    ("Mode1 破碎改造读不到词缀三次停止", () => WithTempDirectory(CraftFlowChecks.Mode1FracturedAlterationStopsAfterThreeZeroResults)),
    ("退出保存错误必须走系统提示", ExitWarningChecks.ExitSaveErrorsUseNativeDialog),
    ("启动权限提示策略与交接参数", AdminLaunchChecks.PolicyMatrixAndHandoff),
    ("权限提示状态持久化且只提示一次", () => WithTempDirectory(AdminLaunchChecks.PromptStatePersistsOnce)),
    ("零词缀路径保留稀有度、污染和严格通货门禁", () => WithTempDirectory(CraftFlowChecks.MagicZeroKeepsStrictCurrencyGates)),
    ("词缀证据基线和 Shift 下无头触发备用复制", () => WithTempDirectory(CraftFlowChecks.HeaderlessCopyRetriesWithAlternateAndKeepsCurrencyOrder)),
    ("复制证据：完整同文否决无头候选，迟到完整命中归原击", () => WithTempDirectory(CraftFlowChecks.FullCopyOverridesTentativeHit)),
    ("复制证据：排除条件缺少完整文本时只读复查", () => WithTempDirectory(CraftFlowChecks.ExclusionsRequireVerifiableHit)),
    ("复制证据：补点复查按完整文本决定下一击", () => WithTempDirectory(CraftFlowChecks.RecheckUsesFullCopy)),
    ("词缀证据报告保存原文前 2 KB 和全部头计数", () => WithTempDirectory(CraftFlowChecks.AffixStopReportStoresBoundedOriginalTextAndHeaderCounts)),
    ("破碎改造连续相同结果按实际点击统计", () => WithTempDirectory(CraftFlowChecks.FracturedReportCountsConsecutiveUnchangedClicks)),
    ("Mode3 完整洗装流程与后台诊断", () => WithTempDirectory(CraftFlowChecks.Mode3KeepsCurrencyOrderAndWritesMiss)),
    ("Mode3 破碎重铸只变稀有度与富豪崇高后回蓝", () => WithTempDirectory(CraftFlowChecks.Mode3FracturedScouringReusesMagicBase)),
    ("Mode3 破碎蓝装用已有词缀直接进富豪", () => WithTempDirectory(CraftFlowChecks.Mode3FracturedMagicUsesCurrentAffixes)),
    ("Mode3 破碎改造与重铸复查接住晚到变化", () => WithTempDirectory(CraftFlowChecks.Mode3FracturedRechecksLateChanges)),
    ("Mode3 破碎重铸拒绝锁词和剩余词缀异常", () => WithTempDirectory(CraftFlowChecks.Mode3FracturedScouringRejectsUnexpectedAffixes)),
    ("Mode3 破碎启动检查锁词与普通底材蜕变坐标", () => WithTempDirectory(CraftFlowChecks.Mode3FracturedChecksBeforeSpendingCurrency)),
    ("Mode3 慢写盘时缓冲最新样本", () => WithTempDirectory(CraftFlowChecks.Mode3DiagnosticsBufferNewestSamples)),
    ("Mode3 诊断写入异常后继续处理后续样本", CraftFlowChecks.Mode3DiagnosticsContinuesAfterUnexpectedBatchFailure),
    ("单通货旧数量统一为主1次0且保留排除规则", SingleCurrencyUsesOnePrimaryHit),
    ("剪贴板只接受合法物品文本头", ClipboardItemHeaderValidation),
    ("输入层点击间隔计算", CraftClickIntervalSemantics),
    ("连点器左上角安全区判定", ClickerTopLeftSafetyZone),
    ("Clicker 和 KeyLoop 仅保留热键运行入口", ToolPagesUseHotkeysForRuntimeStart),
    ("滑块开关包含缓动动画", SwitchStyleContainsMotionAnimation),
    ("设置热键捕获成对暂停和恢复注册", SettingsHotkeyCaptureIsSymmetric),
    ("三个按键录制入口共用归属与恢复重试", KeyLoopAuditFixChecks.SharedCaptureKeepsOneOwnerAndAllowsRestoreRetry),
    ("热键注册器替换钩子只在用例中使用", HotkeyRegistrationOverrideStaysTestOnly),
    ("启动性能覆盖首帧和 Craft 初始化", StartupTimingMarkersCoverFirstRender),
    ("启动测量不能在日常目录或未标记副本绕过单实例", StartupProfilesRequireOwnedCopy),
    ("延迟通知支持首次显示隐藏及丢弃退出后的排队请求", LazyNotificationLifecycleIsSafe),
    ("Mode1 完整物品状态变化判定", Mode1ItemStateChangeDetection),
    ("Mode1 状态同步超时有安全下限", Mode1StateSyncTimeoutPolicy),
    ("Mode2/3 通货状态转换矩阵", CurrencyTransitionMatrix),
    ("Hold 组合热键保留修饰键", HoldHotkeyKeepsModifiers),
    ("Hold 支持独立修饰键", HoldSupportsStandaloneModifier),
    ("修饰键状态判定支持左右按键", ModifierStateSupportsLeftAndRightKeys),
    ("公共热键层统一执行前台门禁", HotkeyManagerEnforcesForegroundPolicy),
    ("热键注销阻止排队旧回调且保留新事件顺序", UnregisteredHotkeysDiscardQueuedCallbacks),
    ("游戏内运行异常统一进入置顶提示", RuntimeFailuresReachTopmostNotification),
    ("设置页按语义检测组合热键冲突", SettingsDetectsSemanticHotkeyConflicts),
    ("新热键优先并清空所有语义冲突项", NewHotkeyClearsSemanticConflicts),
    ("七项热键互相覆盖与单项清空", HotkeysSupportReassignmentAndClearing),
    ("空热键可校验、保存并完整往返", EmptyHotkeysRoundTrip),
    ("洗装停止热键缺失或非法时拒绝启动", CraftRequiresValidStopHotkey),
    ("设置页拒绝路径和控制字符", SettingsRejectsUnsafeValues),
    ("Ctrl 按住连点与 Craft 启用状态互斥", CtrlHoldClickerConflictsWithCraft),
    ("热键重注册失败恢复旧配置", HotkeyTransactionRollsBackOnFailure),
    ("保存失败恢复完整设置与旧热键", SettingsSaveFailureRestoresFullDraft),
    ("保存失败且热键恢复异常时明确提示", SettingsRollbackFailureIsReported),
    ("工具开关保存失败恢复启用状态和热键且可重试", ToolEnablementSaveFailureRollsBack),
    ("工具开关校验注册和停止失败均不写入配置", ToolEnablementFailuresDoNotPersist),
    ("工具开关恢复异常不误报恢复成功", ToolEnablementRollbackFailureIsReported),
    ("回城命令拒绝控制字符且保存失败保留原命令", HideoutCommandFailuresPreservePrevious),
    ("自动检测目标保存失败恢复原前台保护", AutoDetectedTargetSaveFailureRollsBack),
    ("SettingsTool 使用 host 分节完整往返", SettingsToolHostSectionRoundTrip),
    ("流动速度完整往返且保存失败保持原值", GradientSpeedSettingsRoundTrip),
    ("宿主只汇总已启用工具的热键", ToolHostBuildsEnabledHotkeySet),
    ("组合启停后只注册当前工具热键", HotkeyCombinationChecks.OnlyEnabledToolsSurviveCombinationChanges),
    ("重注册清空旧热键 id 不再派发", HotkeyCombinationChecks.StaleHotkeyIdsCannotDispatchAfterReRegister),
    ("重复拨动开关也重建热键", HotkeyCombinationChecks.RepeatedToggleReconcilesWithoutChangingState),
    ("宿主跳过全部未绑定热键", ToolHostSkipsUnassignedHotkeys),
    ("音效扫描和路径解析限制在 sounds 目录", SoundFilesStayInsideSoundDirectory),
    ("网络版本比较使用 Version 语义", NetworkVersionComparisonIsNumeric),
    ("更新清单需要可信签名且兼容字段绑定", UpdateProtocolChecks.ManifestRequiresTrustedSignatureAndLegacyBinding),
    ("更新清单拒绝危险路径和异常字段", UpdateProtocolChecks.ManifestRejectsUnsafeOrMalformedSignedFields),
    ("自动更新仅允许兼容的版本前进", UpdateProtocolChecks.ManifestAppliesOnlyForwardCompatibleUpdates),
    ("文件清单保护配置并要求可信资源基线", UpdateProtocolChecks.FileManifestProtectsConfigurationAndResourceBaselines),
    ("更新ZIP仅暂存声明文件且不碰用户数据", UpdateProtocolChecks.PackageStagesOnlyDeclaredFilesAndPreservesUserData),
    ("更新包大小或哈希不符即拒绝", UpdateProtocolChecks.PackageRejectsSizeAndHashMismatch),
    ("更新包拒绝重复歧义和危险路径", UpdateProtocolChecks.PackageRejectsAmbiguousEntriesAndUnsafePaths),
    ("更新下载拒绝重定向和HTTP错误", UpdateProtocolChecks.PackageRejectsRedirectsAndHttpErrors),
    ("取消下载不覆盖既存文件", UpdateProtocolChecks.PackageCancellationAndExistingFilesArePreserved),
    ("更新退出许可要求准备保存和任务完整结束", UpdateIntegrationChecks.ExitPermissionRequiresEveryCompletion),
    ("新版健康确认前不修改玩家配置", UpdateIntegrationChecks.StartupValidationDoesNotWritePlayerData),
    ("停止标记不能冒充运行任务已经结束", UpdateIntegrationChecks.StoppingFlagIsNotWorkerExitProof),
    ("已发现新版但签名失败仍要求退出", UpdateIntegrationChecks.InvalidSignedUpdateStillRequiresExit),
    ("普通启动取得单实例锁后复核更新租约", UpdateIntegrationChecks.StartupRechecksUpdateLeaseAfterInstanceLock),
    ("多文件更新成功仅替换清单声明变更", UpdateRunnerChecks.BatchSuccessChangesOnlyDeclaredFiles),
    ("旧进程退出但未许可时不能替换", UpdateRunnerChecks.ParentExitWithoutApprovalNeverWrites),
    ("更新交接绑定原进程身份", UpdateRunnerChecks.ParentIdentityMustMatchBeforeReady),
    ("更新批次中途失败整批还原并移除新增", UpdateRunnerChecks.PartialBatchFailureRestoresEarlierAndAddedFiles),
    ("新版启动失败整批恢复且不启动旧界面", UpdateRunnerChecks.FailedStartupRestoresBatchWithoutOldAutoRestart),
    ("未就绪新进程未退出时禁止不安全回滚", UpdateRunnerChecks.LiveUnconfirmedProcessPreventsUnsafeRollback),
    ("用户修改资源冲突拒绝整批更新", UpdateRunnerChecks.UserResourceConflictRejectsWholeUpdate),
    ("更新中途资源被编辑也保留用户文件", UpdateRunnerChecks.MidBatchResourceEditIsPreserved),
    ("健康新版等待整批提交后才获输入许可", UpdateRunnerChecks.HealthyProgramWaitsForCommitPermission),
    ("防降级版本下限不能被重试绕过", UpdateRunnerChecks.DowngradeFloorCannotBeOverriddenByRetry),
    ("更新会话篡改不能改写目标或清单", UpdateRunnerChecks.SessionTamperingCannotChangeTargetOrManifest),
    ("已接受同版本禁止更换发布包", UpdateRunnerChecks.SameAcceptedVersionCannotChangePackage),
    ("版本记录持久化失败不得放行新版", UpdateRunnerChecks.AcceptedRecordFailureCannotEnableNewProgram),
    ("中断更新阻止混合版本启动并支持离线恢复", UpdateRunnerChecks.InterruptedBatchBlocksStartupAndCanRecoverOffline),
    ("损坏更新会话阻止启动并提示保留恢复材料", UpdateRunnerChecks.CorruptSessionBlocksStartupWithPreservationGuidance),
    ("无事务时普通启动不要求更新适用路径", UpdateRunnerChecks.OrdinaryStartupWithoutTransactionsDoesNotRequireUpdatePath),
    ("手动恢复参数错误返回可显示原因", UpdateRunnerChecks.ManualRecoveryInvalidArgumentsExplainFailure),
    ("恢复更新拒绝运行中或无关目标", UpdateRunnerChecks.RecoveryRefusesLiveOrUnrelatedTarget),
    ("主EXE改名仍保持失败记录与版本地板", UpdateRunnerChecks.MainRenameKeepsFailureAndVersionFloor),
    ("不同安装目录更新状态互相独立", UpdateRunnerChecks.SeparateInstallationsKeepIndependentReleaseState),
    ("清单内未变文件不写入且保留时间戳", UpdateAcceptanceChecks.UnchangedManifestFileIsNeverWritten),
    ("EXE单文件事务完整保留配置", UpdateAcceptanceChecks.ExeOnlyTransactionKeepsConfiguration),
    ("主EXE真实占用时回滚先前变更", UpdateAcceptanceChecks.LockedMainFileRollsBackEarlierChanges),
    ("真实只读资源失败后恢复主EXE", UpdateAcceptanceChecks.ReadOnlyResourceRollsBackChangedExecutable),
    ("真实只读主EXE保持并恢复先前DLL", UpdateAcceptanceChecks.ReadOnlyMainFileIsPreserved),
    ("16MiB主文件与64项清单真实文件事务", UpdateAcceptanceChecks.LargePackageAndSixtyFourFilesCompleteTransaction),
    ("65项清单在安装写入前拒绝", UpdateAcceptanceChecks.SixtyFifthEntryIsRejectedWithoutInstallationWrites),
    ("网页入口仅接受合法 HTTP(S) 地址", BrowserLinksRequireWebAddresses),
    ("新版信息验证版本号和下载地址", NetworkValidatesVersionData),
    ("更新检查允许较慢响应且等待十秒", NetworkTimeoutChecks.VersionCheckAllowsSlowHeaders),
    ("更新检查十秒期限覆盖响应体读取", NetworkTimeoutChecks.VersionCheckTimeoutCoversBodyRead),
    ("签到和广告网络请求仍限制五秒", NetworkTimeoutChecks.PingAndAdsKeepFiveSecondTimeout),
    ("广告跳过坏条目并保留其他内容", NetworkKeepsValidAds),
    ("广告兼容旧文案并独立校验图片和字体样式", AdNetworkChecks.ReadsOptionalFieldsAndKeepsLegacyText),
    ("广告图片支持两种格式并限制地址、体积和尺寸", AdNetworkChecks.LoadsFrozenImagesAndRejectsInvalidSources),
    ("网络故障和过大响应留日志且不强退", NetworkFailuresAreDiagnosable),
    ("应用取消终止网络请求且不当作故障", NetworkCancellationIsRespected),
    ("统计请求保留固定载荷和版本请求头", NetworkPingUsesFixedPayload),
    ("匿名统计载荷不包含本机数据", PingPayloadContainsOnlyFixedFields),
    ("单文件发布配置保留 WPF 和资源安全选项", PublishProfileKeepsSafeWpfOptions),
    ("空目标进程采用 fail-closed", EmptyTargetProcessIsNotForeground),
    ("程序集版本与本次修复版本一致", AssemblyVersionIsCurrent),
    ("Craft 常驻任务可以正式关闭", CraftEngineCanShutdownWhileIdle),
    ("Clicker 常驻任务可暂停停止并关闭", ClickerEngineLifecycleIsSafe),
    ("KeyLoop 独立槽位可暂停停止并关闭", KeyLoopEngineLifecycleIsSafe),
    ("Craft 运行配置使用深拷贝快照", CraftRulesSnapshotIsIndependent),
    ("淡彩弹窗保持按钮、模态、长文与自动消失行为", PromptChecks.Run),
    ("T11 实际窗口布局、切页保存与渐变生命周期", AppearanceChecks.Run),
    ("Mode2/3 任意编辑后启动校验上限", MultiCurrencyLimitsAreCheckedAtStart),
    // WPF 用例：放在真实窗口用例之后，复用它们创建的 Application（见 RunOnSta）。
    ("槽位录制保存失败仍恢复热键", KeyLoopCaptureChecks.SaveFailureStillRestoresHotkeys),
};

// 只跑名字包含关键字的用例：ShiKe.InternalTests.exe --filter 庄园工艺
// 小改动不值得每次都跑全套，全量留给发布前。
var filter = args.Length >= 2 && args[0] == "--filter" ? args[1] : null;
var selected = filter is null
    ? tests
    : tests.Where(test => test.Name.Contains(filter, StringComparison.Ordinal)).ToArray();
if (selected.Length == 0)
{
    Console.Error.WriteLine($"FAIL 没有名称包含「{filter}」的用例");
    return 1;
}

var failed = 0;
foreach (var (name, run) in selected)
{
    try
    {
        run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception ex)
    {
        failed++;
        Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
    }
}

if (!Diag.Shutdown(TimeSpan.FromSeconds(2)))
{
    Console.Error.WriteLine("FAIL 内部用例日志退出刷新未完成");
    return 2;
}
Console.WriteLine($"RESULT total={selected.Length}, passed={selected.Length - failed}, failed={failed}");
return failed == 0 ? 0 : 1;

static void ItemNameMatchesWithoutIncreasingAffixCount()
{
    var parsed = AffixEngine.ParseItem(MagicItemWithOneAffix());
    Equal(1, parsed.ExplicitAffixCount, "装备名/基础类型不得增加词缀数");

    var rules = Rules("霜语");
    var result = AffixEngine.CheckAffixes(parsed, rules);
    Equal(1, result.PrimaryHits, "装备名必须保留宽松匹配能力");
}

static void OneExplicitAffixIsCounted()
{
    var parsed = AffixEngine.ParseItem(MagicItemWithOneAffix());
    Equal(1, parsed.ExplicitAffixCount, "一条前缀应计为 1");
    Equal(1, AffixEngine.GetAffixCount(MagicItemWithOneAffix()), "兼容计数 API 应返回真实词缀数");
}

static void RealBowSampleIsOnePhysicalPrefix()
{
    const string text = """
        物品类别: 弓
        稀 有 度: 魔法
        锻炼的脊弓
        -----
        弓
        物理伤害: 78-188 (augmented)
        攻击暴击率: 6.50%
        每秒攻击次数: 1.40
        ------------
        需求:
        等级: 64
        敏捷: 212 (unmet)
        ---------------
        ## 插槽: W
        ## 物品等级: 86
        { 前缀属性 "锻炼的" (等阶：2) — 伤害, 物理, 攻击 }
        该装备附加 40(30-40) - 73(63-73) 基础物理伤害
        ----------------------------------
        出售获得通货:非绑定
        """;

    var parsed = AffixEngine.ParseItem(text);
    Equal(1, parsed.ExplicitAffixCount, "实机样本应识别为恰好一条显式词缀");
    var result = AffixEngine.CheckAffixes(parsed, Rules("基础物理"));
    Equal(1, result.PrimaryHits, "基础物理规则应命中显式词缀描述");
}

static void RealMode3RareBowMatchesTwoPrimaryOneSecondary()
{
    const string text = """
        物品类别: 弓
        稀 有 度: 稀有
        硫石 禁域
        脊弓
        --
        弓
        物理伤害: 38-115
        火焰，冰霜，闪电伤害: 93-191 (augmented), 11-208 (augmented)
        攻击暴击率: 6.50%
        每秒攻击次数: 1.50 (augmented)
        ------------------------
        需求:
        等级: 64
        敏捷: 212 (unmet)
        ---------------
        ## 插槽: W
        ## 物品等级: 86
        { 前缀属性 "焚烧的" (等阶：4) — 伤害, 元素, 火焰, 攻击 }
        该装备附加 93(85-115) - 191(172-200) 基础火焰伤害
        { 前缀属性 "注入的" (等阶：5) — 伤害, 元素, 攻击 }
        攻击技能的元素伤害提高 45(36-51)%
        { 前缀属性 "电弧的" (等阶：5) — 伤害, 元素, 闪电, 攻击 }
        该装备附加 11(11-14) - 208(208-242) 基础闪电伤害
        { 后缀属性 "技巧之" (等阶：5) — 攻击, 速度 }
        攻击速度加快 7(5-7)%
        --------------
        出售获得通货:非绑定
        """;

    var parsed = AffixEngine.ParseItem(text);
    Equal(ItemRarity.Rare, parsed.Rarity, "实机样本稀有度应为稀有");
    Equal(4, parsed.ExplicitAffixCount, "实机样本应有三前缀一后缀");

    var rules = new CraftRules { Mode = CraftMode.AltAugRegal, PrimaryHitCount = 2, SecondaryHitCount = 1 };
    foreach (var rule in new[] { "无情", "独裁", "迸出", "晶化", "汽化", "焦化", "基础物理", "基础火", "基础电" })
        rules.PrimaryAffixes.Add(new AffixRule { Text = rule });
    foreach (var rule in new[] { "速度", "暴", "命中", "敏捷" })
        rules.SecondaryAffixes.Add(new AffixRule { Text = rule });

    var result = AffixEngine.CheckAffixes(parsed, rules);
    Equal(2, result.PrimaryHits, "基础火和基础电应各命中一个实际前缀");
    Equal(1, result.SecondaryHits, "速度应命中实际后缀");
    True(result.MeetsFinalRules(rules), "主2次1样本必须通过终检");
}

static void TwoExplicitAffixesAreCounted()
{
    const string text = """
        物品类别: 单手剑
        稀 有 度: 魔法
        霜语
        皇家短剑
        --------
        { 前缀属性 "急冻的" (等阶：6) — 伤害, 元素, 冰霜, 攻击 }
        该装备附加 52 - 81 基础冰霜伤害
        { 后缀属性 "技艺之" (等阶：3) — 攻击, 速度 }
        增加 12% 攻击速度
        --------
        物品等级: 84
        """;

    var parsed = AffixEngine.ParseItem(text);
    Equal(2, parsed.ExplicitAffixCount, "一前缀一后缀应计为 2");
}

static void ParentheticalNotesAreIgnored()
{
    var parsed = AffixEngine.ParseItem(MagicItemWithOneAffix());
    False(parsed.MatchLines.Any(line => line.Contains("吸取", StringComparison.Ordinal)), "ASCII 括号说明不应进入匹配语料");
    False(parsed.MatchLines.Any(line => line.Contains("中文说明", StringComparison.Ordinal)), "中文括号说明不应进入匹配语料");
}

static void OneAffixCannotSatisfyTwoRulesInSamePool()
{
    var parsed = AffixEngine.ParseItem(MagicItemWithOneAffix());
    var rules = new CraftRules { PrimaryHitCount = 2 };
    rules.PrimaryAffixes.Add(new AffixRule { Text = "急冻的" });
    rules.PrimaryAffixes.Add(new AffixRule { Text = "冰霜伤害" });

    var result = AffixEngine.CheckAffixes(parsed, rules);
    Equal(1, result.PrimaryHits, "同一词缀的属性头和描述必须作为一个逻辑候选");
}

static void MagicNameDoesNotDuplicateExplicitAffix()
{
    const string text = """
        物品类别: 弓
        稀 有 度: 魔法
        迸出的 脊弓
        --------
        { 前缀属性 "迸出的" (等阶：3) — 伤害, 物理, 攻击 }
        物理伤害提高 55%
        该装备附加 8 - 14 基础物理伤害
        { 后缀属性 "壁垒之" (等阶：7) — 防御 }
        +12 点护甲
        --------
        物品等级: 86
        """;

    var parsed = AffixEngine.ParseItem(text);
    Equal(2, parsed.ExplicitAffixCount, "样本应包含两条真实词缀");

    var rules = new CraftRules { PrimaryHitCount = 2 };
    rules.PrimaryAffixes.Add(new AffixRule { Text = "迸出" });
    rules.PrimaryAffixes.Add(new AffixRule { Text = "基础物理" });

    var result = AffixEngine.CheckAffixes(parsed, rules);
    Equal(1, result.PrimaryHits, "魔法名称和显式正文描述的是同一物理词缀，不得算成两次命中");
    Equal("迸出", result.MatchedPrimaryRules.Single(), "应优先把规则绑定到显式词缀块");
}

static void OneCandidateCannotSatisfyPrimaryAndSecondary()
{
    var parsed = AffixEngine.ParseItem(MagicItemWithOneAffix());
    var rules = new CraftRules { PrimaryHitCount = 1, SecondaryHitCount = 1 };
    rules.PrimaryAffixes.Add(new AffixRule { Text = "冰霜伤害" });
    rules.SecondaryAffixes.Add(new AffixRule { Text = "急冻的" });

    var result = AffixEngine.CheckAffixes(parsed, rules);
    Equal(1, result.PrimaryHits, "主池应先消费该显式词缀");
    Equal(0, result.SecondaryHits, "次池不得重复消费同一显式词缀");
}

static void DuplicateRuleAcrossPoolsIsRejected()
{
    var rules = new CraftRules { PrimaryHitCount = 1 };
    rules.PrimaryAffixes.Add(new AffixRule { Text = "基础物理" });
    rules.ExcludeAffixes.Add(new AffixRule { Text = "基础物理" });

    var (ok, message) = rules.Validate();
    False(ok, "同一规则不得同时存在于命中池和排除池");
    True(message.Contains("基础物理", StringComparison.Ordinal), "校验错误应指出冲突规则");
}

static void CraftRejectsInvalidRuleBounds()
{
    foreach (var mode in new[] { CraftMode.Single, CraftMode.AltAug, CraftMode.AltAugRegal })
    {
        // 主0且次0：MeetsFinalRules 对任何物品都为真，第一次转换就会报「匹配成功」——任何模式都要拒绝。
        var rules = new CraftRules { Mode = mode, PrimaryHitCount = 0, SecondaryHitCount = 0 };
        False(rules.Validate().Ok, "主0且次0 会让第一次转换就判成功，必须在启动前拒绝");

        // 单池为 0 仍然合法：只要另一个池有要求（Mode1 固定主1次0，走各自的池校验）。
        if (mode != CraftMode.Single)
        {
            var onePool = new CraftRules { Mode = mode, PrimaryHitCount = 0, SecondaryHitCount = 1 };
            onePool.SecondaryAffixes.Add(new AffixRule { Text = "生命" });
            True(onePool.Validate().Ok, "只要求次池（主0）必须仍然合法");
        }

        rules.PrimaryHitCount = -1;
        False(rules.Validate().Ok, "负主命中数不得放宽规则");
        rules.PrimaryHitCount = 0;
        rules.SecondaryHitCount = -1;
        False(rules.Validate().Ok, "负次命中数不得放宽规则");
    }
    var unknown = new CraftRules { Mode = (CraftMode)99, PrimaryHitCount = 0, SecondaryHitCount = 0 };
    False(unknown.Validate().Ok, "未知模式不能进入任何通货流程");
}

static void LegacySettingsMigrationKeepsOriginalBackup()
{
    WithTempDirectory(directory =>
    {
        const string original = """
            {
              "hotkey_start": "F3",
              "delay_ms": 77,
              "clicker_hotkey": "F10",
              "clicker_hold_hotkey": "F12",
              "clicker_interval_ms": 44,
              "clicker_button": "right",
              "hideout_enabled": true,
              "target_process": "PathOfExile_x64.exe"
            }
            """;
        var settingsPath = Path.Combine(directory, "settings.json");
        File.WriteAllText(settingsPath, original);

        var storage = new StorageService(directory);
        var migrated = storage.LoadSettings();

        True(File.Exists(settingsPath), "迁移后 settings.json 必须存在");
        Equal(original, File.ReadAllText(settingsPath + ".bak"), "备份必须保留迁移前原始字节");
        Equal("F3", migrated["host"]?["hotkeys"]?["start"]?.GetValue<string>() ?? "", "启动热键迁移错误");
        Equal(77, migrated["craft"]?["delay_ms"]?.GetValue<int>() ?? 0, "Craft 延迟迁移错误");
        Equal("F10", migrated["clicker"]?["hotkey"]?.GetValue<string>() ?? "", "Clicker 切换热键迁移错误");
        Equal("F12", migrated["clicker"]?["hold_hotkey"]?.GetValue<string>() ?? "", "Clicker Hold 热键迁移错误");
        Equal(44, migrated["clicker"]?["interval_ms"]?.GetValue<int>() ?? 0, "Clicker 间隔迁移错误");
        Equal("right", migrated["clicker"]?["button"]?.GetValue<string>() ?? "", "Clicker 鼠标键迁移错误");
        Equal(true, migrated["hideout"]?["enabled"]?.GetValue<bool>() ?? false, "Hideout 开关迁移错误");

        var secondLoad = storage.LoadSettings();
        Equal(77, secondLoad["craft"]?["delay_ms"]?.GetValue<int>() ?? 0, "第二次加载应保持迁移结果");
    });
}

static void HideoutOnlySectionIsRecognized()
{
    WithTempDirectory(directory =>
    {
        var settingsPath = Path.Combine(directory, "settings.json");
        File.WriteAllText(settingsPath, "{\"hideout\":{\"enabled\":true,\"hotkey\":\"F4\"}}");

        var storage = new StorageService(directory);
        var settings = storage.LoadSettings();

        Equal(true, settings["hideout"]?["enabled"]?.GetValue<bool>() ?? false, "Hideout 分节应原样加载");
        False(File.Exists(settingsPath + ".bak"), "合法分节文件不应触发迁移备份");
    });
}

static void SectionUpdatePreservesOtherSections()
{
    WithTempDirectory(directory =>
    {
        var storage = new StorageService(directory);
        storage.SaveSettings(new JsonObject
        {
            ["craft"] = new JsonObject { ["delay_ms"] = 66 },
            ["hideout"] = new JsonObject { ["enabled"] = false },
        });

        storage.UpdateSettings(settings => settings["host"] = new JsonObject { ["target_process"] = "PathOfExile_x64.exe" });
        var loaded = storage.LoadSettings();

        Equal(66, loaded["craft"]?["delay_ms"]?.GetValue<int>() ?? 0, "更新 host 不得丢失 craft");
        Equal(false, loaded["hideout"]?["enabled"]?.GetValue<bool>() ?? true, "更新 host 不得丢失 hideout");
        Equal("PathOfExile_x64.exe", loaded["host"]?["target_process"]?.GetValue<string>() ?? "", "host 更新未保存");
    });
}

static void MissingDataFilesRemainSupported()
{
    WithTempDirectory(directory =>
    {
        var storage = new StorageService(directory);
        Equal(0, storage.LoadSettings().Count, "首次使用缺少设置应返回空分节");
        Equal(0, storage.LoadCoordinates().Count, "缺少坐标应返回空字典");
        True(storage.LoadRules() is null, "缺少规则应保持未配置状态");
        True(storage.LoadPreset("未创建") is null, "缺少预设应返回未找到");
        storage.SaveRules(new JsonObject { ["primary_affixes"] = new JsonArray("物理伤害") });
        storage.SaveCoordinates(new Dictionary<string, Point> { ["item"] = new(-20, 30) });
        storage.UpdateSettings(root => root["host"] = new JsonObject());
        Equal(new Point(-20, 30), storage.LoadCoordinates()["item"], "合法负坐标必须保持兼容");
    });
}

static void DamagedSettingsAreNotOverwritten()
{
    WithTempDirectory(directory =>
    {
        var path = Path.Combine(directory, "settings.json");
        var storage = new StorageService(directory);
        foreach (var (text, kind) in new (string, StorageFailureKind)[]
        {
            ("{", StorageFailureKind.InvalidJson),
            ("{\"host\":{\"auto_detect_poe\":true,\"auto_detect_poe\":false}}", StorageFailureKind.InvalidJson),
            ("[]", StorageFailureKind.InvalidData),
            ("null", StorageFailureKind.InvalidData),
            ("{\"host\":[]}", StorageFailureKind.InvalidData),
            ("{\"host\":null}", StorageFailureKind.InvalidData),
            ("{\"host\":{\"hotkeys\":null}}", StorageFailureKind.InvalidData),
            ("{\"host\":{\"hotkeys\":{\"stop\":6}}}", StorageFailureKind.InvalidData),
            ("{\"host\":{\"auto_detect_poe\":\"true\"}}", StorageFailureKind.InvalidData),
            ("{\"craft\":{\"delay_ms\":\"33\"}}", StorageFailureKind.InvalidData),
            ("{\"craft\":{\"sound_enabled\":null}}", StorageFailureKind.InvalidData),
            ("{\"clicker\":{\"hold_hotkey\":11}}", StorageFailureKind.InvalidData),
            ("{\"hideout\":{\"command\":false}}", StorageFailureKind.InvalidData),
            ("{\"keyloop\":{\"slots\":{}}}", StorageFailureKind.InvalidData),
            ("{\"keyloop\":{\"slots\":[null]}}", StorageFailureKind.InvalidData),
            ("{\"keyloop\":{\"slots\":[{\"enabled\":1}]}}", StorageFailureKind.InvalidData),
            ("{\"keyloop\":{\"slots\":[{\"delay_s\":\"1\"}]}}", StorageFailureKind.InvalidData),
            ("{\"potion\":{\"enabled\":true,\"slots\":\"bad\"}}", StorageFailureKind.InvalidData),
            ("{\"potion\":{\"enabled\":null}}", StorageFailureKind.InvalidData),
            ("{\"potion\":{\"hotkey\":10}}", StorageFailureKind.InvalidData),
            ("{\"potion\":{\"slots\":[null]}}", StorageFailureKind.InvalidData),
            ("{\"potion\":{\"slots\":[{\"enabled\":\"true\"}]}}", StorageFailureKind.InvalidData),
            ("{\"potion\":{\"slots\":[{\"key\":1}]}}", StorageFailureKind.InvalidData),
            ("{\"delay_ms\":null}", StorageFailureKind.InvalidData),
            ("{\"key_loop_slots\":[false]}", StorageFailureKind.InvalidData),
            ("{\"clicker_interval_ms\":\"wrong\"}", StorageFailureKind.InvalidData),
        })
        {
            File.WriteAllText(path, text);
            ExpectStorageFailure(() => storage.LoadSettings(), kind, path);
            ExpectStorageFailure(() => storage.UpdateSettings(root => root["host"] = new JsonObject()), kind, path);
            ExpectStorageFailure(() => storage.SaveSettings(new JsonObject()), kind, path);
            Equal(text, File.ReadAllText(path), "读取和后续保存均不得覆盖原始损坏设置");
            False(File.Exists(path + ".bak"), "未成功解析的内容不得触发迁移");
        }
    });
}

static void LegacyAndCurrentPotionSlotsLoad()
{
    WithTempDirectory(directory =>
    {
        File.WriteAllText(Path.Combine(directory, "settings.json"), """
            {"potion":{"enabled":true,"slots":[true,false,{"enabled":true,"key":"Oem3"}]}}
            """);
        var storage = new StorageService(directory);
        var tool = new PotionTool();
        tool.LoadSettings(JsonSerializer.SerializeToElement(storage.LoadSettings()["potion"]));
        True(tool.IsEnabled && tool.IsSlotEnabled(0) && !tool.IsSlotEnabled(1) && tool.IsSlotEnabled(2),
            "同一数组中的旧版和现行槽位均须加载启用状态");
        Equal("1", tool.SlotKey(0), "旧版布尔槽位使用原默认键位");
        Equal("Oem3", tool.SlotKey(2), "现行槽位保存自定义键位");
        ToolSettingsPersistence.SaveSections(storage, [tool]);
        var saved = storage.LoadSettings()["potion"]!["slots"]!;
        True(saved[0]!["enabled"]!.GetValue<bool>() && !saved[1]!["enabled"]!.GetValue<bool>() &&
             saved[2]!["key"]!.GetValue<string>() == "Oem3", "保存转换为现行格式后仍保留药剂槽设置");
    });
}

static void InvalidCoordinatesAreNotOverwritten()
{
    WithTempDirectory(directory =>
    {
        var path = Path.Combine(directory, "coordinates.json");
        const string text = "{\"item\":[10,20],\"alteration\":[\"bad\",30]}";
        File.WriteAllText(path, text);
        var storage = new StorageService(directory);
        ExpectStorageFailure(() => storage.LoadCoordinates(), StorageFailureKind.InvalidData, path);
        ExpectStorageFailure(() => storage.SaveCoordinates(new Dictionary<string, Point> { ["item"] = new(1, 2) }),
            StorageFailureKind.InvalidData, path);
        Equal(text, File.ReadAllText(path), "不得把部分读取成功的坐标写回原文件");
    });
}

static void InvalidRulesAndPresetsAreProtected()
{
    WithTempDirectory(directory =>
    {
        var storage = new StorageService(directory);
        var rulesPath = Path.Combine(directory, "rules.json");
        Directory.CreateDirectory(Path.Combine(directory, "presets"));
        var presetPath = Path.Combine(directory, "presets", "损坏.json");
        var replacement = new JsonObject { ["primary_hit_count"] = 1 };
        foreach (var text in new[]
        {
            "{\"primary_affixes\":\"bad\"}", "{\"primary_affixes\":null}",
            "{\"mode\":\"unknown\"}", "{\"mode\":0}", "{\"mode\":null}",
            "{\"primary_hit_count\":\"1\"}", "{\"secondary_hit_count\":null}",
        })
        {
            File.WriteAllText(rulesPath, text);
            File.WriteAllText(presetPath, text);
            ExpectStorageFailure(() => storage.LoadRules(), StorageFailureKind.InvalidData, rulesPath);
            ExpectStorageFailure(() => storage.SaveRules(replacement), StorageFailureKind.InvalidData, rulesPath);
            ExpectStorageFailure(() => storage.LoadPreset("损坏"), StorageFailureKind.InvalidData, presetPath);
            ExpectStorageFailure(() => storage.SavePreset("损坏", replacement), StorageFailureKind.InvalidData, presetPath);
            Equal(text, File.ReadAllText(rulesPath), "规则原件必须保留");
            Equal(text, File.ReadAllText(presetPath), "预设原件必须保留");
        }

        storage.SavePreset("旧字典词缀", JsonNode.Parse("{\"primary_affixes\":[{\"text\":\"物理伤害\"}]}")!.AsObject());
        True(storage.LoadPreset("旧字典词缀")?["primary_affixes"] is JsonArray,
            "旧字符串和字典词缀格式均应保持可加载");
    });
}

static void InaccessibleFilesRemainIntact()
{
    WithTempDirectory(directory =>
    {
        var path = Path.Combine(directory, "rules.json");
        const string text = "{\"primary_hit_count\":1}";
        File.WriteAllText(path, text);
        var storage = new StorageService(directory);
        using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            ExpectStorageFailure(() => storage.LoadRules(), StorageFailureKind.FileAccess, path);
            ExpectStorageFailure(() => storage.SaveRules(new JsonObject()), StorageFailureKind.FileAccess, path);
        }
        Equal(text, File.ReadAllText(path), "占用失败后必须保留原件");

        var attributes = File.GetAttributes(path);
        try
        {
            File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
            ExpectStorageFailure(() => storage.SaveRules(new JsonObject()), StorageFailureKind.FileAccess, path);
            Equal(text, File.ReadAllText(path), "只读保存失败后必须保留原件");
        }
        finally { File.SetAttributes(path, attributes); }
        Equal(0, Directory.GetFiles(directory, "*.tmp").Length, "失败的临时写入应得到清理");
    });
}

static void CoordinateSaveFailureCanRetry()
{
    WithTempDirectory(directory =>
    {
        var path = Path.Combine(directory, "coordinates.json");
        const string text = "{\"item\":[1,2]}";
        File.WriteAllText(path, text);
        var storage = new StorageService(directory);
        var recorder = new CoordinateRecorder(storage, () => new Point(20, 30));
        var completed = 0;
        recorder.RecordingCompleted += (_, _) => completed++;
        recorder.StartRecording(new CoordinateSlot { SlotId = "item", DisplayName = "装备" });
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            ExpectStorageFailure(recorder.OnRecordHotkey, StorageFailureKind.FileAccess, path);
        True(recorder.IsRecording, "保存失败不得清除待录制槽位");
        Equal(0, completed, "保存失败不得发布录制成功事件");
        Equal(text, File.ReadAllText(path), "失败时旧坐标必须保留");

        recorder.OnRecordHotkey();
        False(recorder.IsRecording, "重试成功后应结束录制");
        Equal(1, completed, "重试成功只发布一次录制完成");
        Equal(new Point(20, 30), storage.LoadCoordinates()["item"], "重试应保存新位置");
    });
}

static void PresetDeletionPreservesOtherData()
{
    WithTempDirectory(directory =>
    {
        var storage = new StorageService(directory);
        var data = new JsonObject { ["primary_affixes"] = new JsonArray("生命") };
        storage.SaveRules(data);
        storage.SavePreset("待删除", data);
        storage.SavePreset("保留", data);
        var path = Path.Combine(directory, "presets", "待删除.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            ExpectStorageFailure(() => storage.DeletePreset("待删除"), StorageFailureKind.FileAccess, path);
        True(storage.LoadPreset("待删除") is not null, "删除失败应保留原件");
        storage.DeletePreset("待删除");
        True(storage.LoadPreset("待删除") is null, "只应删除选中预设");
        True(JsonNode.DeepEquals(data, storage.LoadPreset("保留")), "其他预设必须保留");
        True(JsonNode.DeepEquals(data, storage.LoadRules()), "当前规则文件必须保留");
    });
}

static void CoordinateBatchClearIsAtomic()
{
    WithTempDirectory(directory =>
    {
        var storage = new StorageService(directory);
        var path = Path.Combine(directory, "coordinates.json");
        storage.SaveCoordinates(new Dictionary<string, Point> { ["item"] = new(1, 2), ["alteration"] = new(3, 4), ["reserved"] = new(9, 9) });
        var original = File.ReadAllText(path);
        var recorder = new CoordinateRecorder(storage, () => null);
        recorder.StartRecording(new CoordinateSlot { SlotId = "item", DisplayName = "装备" });
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            ExpectStorageFailure(() => recorder.ClearCoordinates(["item", "alteration"]), StorageFailureKind.FileAccess, path);
        Equal(original, File.ReadAllText(path), "整组清空失败不能部分清空文件");
        True(recorder.IsRecording, "保存失败应保留录制槽位");
        recorder.ClearCoordinates(["item", "alteration"]);
        False(recorder.IsRecording, "清空成功应取消相关录制");
        var result = storage.LoadCoordinates();
        Equal(1, result.Count, "只清空指定坐标");
        Equal(new Point(9, 9), result["reserved"], "未知保留坐标不能丢失");
    });
}

static void ToolRegistryRejectsInvalidIdentity()
{
    var registry = new ToolRegistry();
    registry.Register(new StubTool("sample", new JsonObject()));
    Throws<InvalidOperationException>(() => registry.Register(new StubTool("SAMPLE", new JsonObject())), "重复标识不能覆盖已有工具");
    Throws<ArgumentException>(() => registry.Register(new StubTool(" ", new JsonObject())), "空标识不能进入存储");
    Equal(1, registry.Tools.Count, "失败注册不得改变已有抽屉");
}

static void ToolSettingsPersistenceRejectsPartialData()
{
    WithTempDirectory(directory =>
    {
        var storage = new StorageService(directory);
        storage.SaveSettings(new JsonObject { ["host"] = new JsonObject(), ["future"] = new JsonObject { ["keep"] = true } });
        var path = Path.Combine(directory, "settings.json");
        var original = File.ReadAllText(path);
        var valid = new StubTool("sample", new JsonObject { ["value"] = 1 });
        Throws<InvalidDataException>(() => ToolSettingsPersistence.SaveSections(storage, [valid, new StubTool("bad", null)]), "非法工具输出应中止整组保存");
        Equal(original, File.ReadAllText(path), "候选序列化失败不能写入部分分节");
        ToolSettingsPersistence.SaveSections(storage, [valid]);
        var saved = storage.LoadSettings();
        True(saved["future"]?["keep"]?.GetValue<bool>() == true, "其他工具分节必须保留");
        Equal(1, saved["sample"]!["value"]!.GetValue<int>(), "有效工具应走统一保存入口");
    });
}

static void ToolStatusesRemainIndependent()
{
    var statuses = new ToolStatusStore();
    var notifications = 0;
    statuses.Changed += () => notifications++;
    statuses.Report("craft", "已完成", false, 8);
    statuses.Report("clicker", "连点中", true);
    statuses.Report("clicker", "连点中", true);
    Equal(2, notifications, "重复状态不应重复刷新界面");
    var craft = statuses.Read("craft");
    True(craft.AnyRunning, "当前抽屉停止不能遮蔽其他运行工具");
    Equal("已完成", craft.Selected!.Text, "其他工具不得覆盖当前抽屉状态");
    Equal(8, craft.Selected.UseCount!.Value, "其他工具不得覆盖洗装计数");
    statuses.Report("clicker", "已停止", false);
    False(statuses.Read("host").AnyRunning, "所有工具停止后标记应空闲");
}

static void PresetNamesStayInsidePresetDirectory()
{
    WithTempDirectory(directory =>
    {
        var storage = new StorageService(directory);
        True(StorageService.TryValidatePresetName("测试 词缀", out _), "合法中文预设名应通过");
        storage.SavePreset("测试 词缀", new JsonObject { ["primary_hit_count"] = 1 });
        True(storage.LoadPreset("测试 词缀") is not null, "合法预设应可保存并读取");

        False(StorageService.TryValidatePresetName("../escape", out _), "目录穿越名称必须被拒绝");
        False(StorageService.TryValidatePresetName("CON", out _), "Windows 保留设备名必须被拒绝");
        False(StorageService.TryValidatePresetName("尾点.", out _), "尾点名称必须被拒绝");
        Throws<ArgumentException>(() => storage.SavePreset("../escape", new JsonObject()),
            "服务层必须独立阻止目录穿越");
        False(File.Exists(Path.Combine(directory, "escape.json")), "预设目录外不得产生文件");
    });
}

static void CursorReadFailureDoesNotSaveZeroCoordinate()
{
    WithTempDirectory(directory =>
    {
        Point? cursor = null;
        var storage = new StorageService(directory);
        var recorder = new CoordinateRecorder(storage, () => cursor);
        var slot = new CoordinateSlot { SlotId = "item", DisplayName = "装备位置" };
        var failures = new List<string>();
        recorder.RecordingFailed += (_, message) => failures.Add(message);

        recorder.StartRecording(slot);
        recorder.OnRecordHotkey();
        True(recorder.IsRecording, "读取失败后应保留录制状态供重试");
        Equal(1, failures.Count, "读取失败应发出一次明确事件");
        True(failures[0].Contains("无法读取鼠标位置", StringComparison.Ordinal) &&
             failures[0].Contains("将鼠标移到「装备位置」后再次按录制热键", StringComparison.Ordinal),
            "读取失败应提示重试动作和当前录制位置");
        Equal(0, storage.LoadCoordinates().Count, "读取失败不得写入 (0,0) 或其他坐标");

        cursor = new Point(123, 456);
        recorder.OnRecordHotkey();
        False(recorder.IsRecording, "成功重试后应退出录制状态");
        var saved = storage.LoadCoordinates()["item"];
        Equal(new Point(123, 456), saved, "成功重试应保存真实坐标");
    });
}

static void ToolSettingsAreLoaded()
{
    var craft = new CraftTool();
    craft.LoadSettings(JsonSerializer.SerializeToElement(new
    {
        delay_ms = 77,
        sound_enabled = false,
        popup_enabled = false,
        clipboard_unchanged_threshold = 12,
        selected_sound = "custom.mp3",
        mode2_scour_alch = true,
        use_exalt = true,
    }));
    Equal(77, craft.DelayMs, "Craft delay 未加载");
    Equal(false, craft.SoundEnabled, "Craft sound 未加载");
    Equal(false, craft.PopupEnabled, "Craft popup 未加载");
    Equal(12, craft.ExhaustionThreshold, "Craft 耗尽阈值未加载");
    Equal("custom.mp3", craft.SelectedSound, "Craft 音效未加载");
    Equal(true, craft.Mode2ScourAlch, "Craft Mode2 子模式未加载");
    Equal(true, craft.UseExalt, "Craft 崇高开关未加载");

    var hideout = new HideoutTool();
    hideout.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = false, hotkey = "F4", command = "/menagerie" }));
    Equal(false, hideout.IsEnabled, "Hideout false 设置未加载");
    Equal("F4", hideout.Hotkey, "Hideout 热键未加载");
    Equal("/menagerie", hideout.Command, "Hideout 命令未加载");
}

static void CraftSettingsRoundTrip()
{
    var source = new CraftTool();
    source.LoadSettings(JsonSerializer.SerializeToElement(new
    {
        enabled = false,
        mode3_debug_delay_ms = 2000,
    }));
    source.DelayMs = 123;
    source.SoundEnabled = false;
    source.PopupEnabled = false;
    source.ExhaustionThreshold = 17;
    source.SelectedSound = "roundtrip.wav";
    source.Mode2ScourAlch = true;
    source.UseExalt = true;

    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream))
        source.SaveSettings(writer);

    var restored = new CraftTool();
    using var document = JsonDocument.Parse(stream.ToArray());
    restored.LoadSettings(document.RootElement);

    Equal(123, restored.DelayMs, "延迟往返失败");
    Equal(false, restored.SoundEnabled, "声音开关往返失败");
    Equal(false, restored.PopupEnabled, "弹窗开关往返失败");
    Equal(17, restored.ExhaustionThreshold, "耗尽阈值往返失败");
    Equal("roundtrip.wav", restored.SelectedSound, "音效文件往返失败");
    Equal(true, restored.Mode2ScourAlch, "Mode2 子模式往返失败");
    Equal(true, restored.UseExalt, "崇高开关往返失败");
    Equal(false, restored.IsEnabled, "Craft 启用状态往返失败");
    False(document.RootElement.TryGetProperty("mode3_debug_delay_ms", out _),
        "正式设置不应继续保存临时 Mode3 调试间隔");
}

static void ClickerSettingsRoundTrip()
{
    var source = new ClickerTool
    {
        Hotkey = "Ctrl+F8",
        HoldHotkey = "Shift+F11",
        IntervalMs = 47,
        MouseButton = ClickerMouseButton.Right,
        NotificationsEnabled = true,
    };
    source.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
    source.Hotkey = "Ctrl+F8";
    source.HoldHotkey = "Shift+F11";
    source.IntervalMs = 47;
    source.MouseButton = ClickerMouseButton.Right;
    source.NotificationsEnabled = true;

    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream))
        source.SaveSettings(writer);

    var restored = new ClickerTool();
    using var document = JsonDocument.Parse(stream.ToArray());
    restored.LoadSettings(document.RootElement);

    Equal("Ctrl+F8", restored.Hotkey, "Clicker 切换热键往返失败");
    Equal("Shift+F11", restored.HoldHotkey, "Clicker 按住热键往返失败");
    Equal(47, restored.IntervalMs, "Clicker 间隔往返失败");
    Equal(ClickerMouseButton.Right, restored.MouseButton, "Clicker 鼠标键往返失败");
    Equal(true, restored.NotificationsEnabled, "Clicker 通知开关往返失败");
    Equal(true, restored.IsEnabled, "Clicker 工具启用状态往返失败");

    restored.LoadSettings(JsonSerializer.SerializeToElement(new { interval_ms = -5, button = "unknown" }));
    Equal(10, restored.IntervalMs, "Clicker 非法低间隔必须收敛到 10ms");
    Equal(ClickerMouseButton.Left, restored.MouseButton, "Clicker 未知按键必须回退左键");
}

static void ClickerDeclaresBothHotkeys()
{
    var tool = new ClickerTool { Hotkey = "Ctrl+F8", HoldHotkey = "Shift+F11" };
    var requests = tool.GetHotkeyRequests();
    Equal(2, requests.Count, "Clicker 必须始终声明两个独立热键");
    Equal("Ctrl+F8", requests[0].Key, "Clicker Toggle 热键错误");
    Equal(HotkeyMode.Toggle, requests[0].Mode, "Clicker 第一个热键必须是 Toggle");
    Equal(true, requests[0].CheckForeground, "Clicker Toggle 必须检查游戏前台");
    Equal("Shift+F11", requests[1].Key, "Clicker Hold 热键错误");
    Equal(HotkeyMode.Hold, requests[1].Mode, "Clicker 第二个热键必须是 Hold");
    Equal(true, requests[1].CheckForeground, "Clicker Hold 必须检查游戏前台");
    True(requests[1].ReleaseHandler is not null, "Clicker Hold 必须提供松开停止回调");
}

static void KeyLoopSettingsRoundTrip()
{
    var source = new KeyLoopTool { Hotkey = "Ctrl+F9", NotificationsEnabled = true };
    source.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
    source.Hotkey = "Ctrl+F9";
    source.NotificationsEnabled = true;
    source.Slots[0].Enabled = true;
    source.Slots[0].Key = "q";
    source.Slots[0].DelaySeconds = 0.4;
    source.Slots[6].Enabled = true;
    source.Slots[6].Key = "F3";
    source.Slots[6].DelaySeconds = 2.5;

    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream))
        source.SaveSettings(writer);

    var restored = new KeyLoopTool();
    using var document = JsonDocument.Parse(stream.ToArray());
    restored.LoadSettings(document.RootElement);
    Equal("Ctrl+F9", restored.Hotkey, "KeyLoop 热键往返失败");
    Equal(true, restored.NotificationsEnabled, "KeyLoop 通知设置往返失败");
    Equal(true, restored.IsEnabled, "KeyLoop 工具启用状态往返失败");
    Equal(true, restored.Slots[0].Enabled, "KeyLoop 槽位启用状态往返失败");
    Equal("q", restored.Slots[0].Key, "KeyLoop 槽位按键往返失败");
    Equal(0.4, restored.Slots[0].DelaySeconds, "KeyLoop 新 delay_s 字段往返失败");
    Equal("F3", restored.Slots[6].Key, "KeyLoop 后五个槽位必须保存");

    var legacy = new KeyLoopTool();
    legacy.LoadSettings(JsonSerializer.SerializeToElement(new
    {
        hotkey = "F10",
        slots = new[] { new { enabled = true, key = "w", delay = 1.7 } },
    }));
    Equal("w", legacy.Slots[0].Key, "KeyLoop 旧槽位按键读取失败");
    Equal(1.7, legacy.Slots[0].DelaySeconds, "KeyLoop 旧 delay 字段读取失败");

    var request = restored.GetHotkeyRequests().Single();
    Equal(HotkeyMode.Toggle, request.Mode, "KeyLoop 热键必须是 Toggle");
    Equal(true, request.CheckForeground, "KeyLoop 热键必须检查游戏前台");
}

static void KeyLoopValidatesEnabledSlots()
{
    var tool = new KeyLoopTool();
    True(tool.ValidateSlots() is not null, "没有启用槽位时必须拒绝启动");
    tool.Slots[0].Enabled = true;
    True(tool.ValidateSlots()?.Contains("尚未设置", StringComparison.Ordinal) == true,
        "启用但未设置按键时必须指出槽位错误");
    tool.Slots[0].Key = "not-a-key";
    True(tool.ValidateSlots()?.Contains("无法识别", StringComparison.Ordinal) == true,
        "无法识别的按键必须拒绝启动");
    tool.Slots[0].Key = "q";
    tool.Slots[0].DelaySeconds = 0.05;
    True(tool.ValidateSlots()?.Contains("延时", StringComparison.Ordinal) == true,
        "越界延时必须拒绝启动");
    tool.Slots[0].DelaySeconds = 0.1;
    True(tool.ValidateSlots() is null, "合法槽位配置应允许启动");
}

static void KeyLoopAndPotionShareSlotConflicts() => RunInSta(() => WithTempDirectory(directory =>
{
    var registry = new ToolRegistry();
    var keyLoop = new KeyLoopTool();
    var potion = new PotionTool();
    registry.Register(keyLoop);
    registry.Register(potion);
    var storage = new StorageService(directory);
    var host = new ToolHost(registry, storage);
    host.Hotkeys.RegistrationOverride = _ => [];
    keyLoop.Initialize(host);
    potion.Initialize(host);
    try
    {
        keyLoop.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
        potion.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
        keyLoop.Slots[0].Enabled = true;
        keyLoop.Slots[0].Key = "6";
        keyLoop.Slots[1].Key = "2"; // 仍在停用的旧槽位
        ToolSettingsPersistence.SaveSections(storage, registry.Tools);

        var path = Path.Combine(directory, "settings.json");
        var saved = File.ReadAllText(path);
        True(IdentifiesSlots(keyLoop.UpdateSlot(0, key: "1"), "按键循环槽位 1", "药剂槽 1"),
            "循环录制应拒绝药剂已用的同一物理键");
        True(IdentifiesSlots(keyLoop.UpdateSlot(1, enabled: true), "按键循环槽位 2", "药剂槽 2"),
            "旧槽位从停用切到启用也须检查药剂冲突");
        Throws<InvalidOperationException>(() => potion.SetSlotKey(0, "6"), "药剂录制应拒绝按键循环已用的键");
        True(keyLoop.Slots[0].Key == "6" && !keyLoop.Slots[1].Enabled && potion.SlotKey(0) == "1" &&
             File.ReadAllText(path) == saved, "拒绝的修改不得改变运行配置和磁盘文件");

        keyLoop.Slots[0].Key = "1"; // 模拟从旧版加载的冲突，不能进入运行。
        keyLoop.Slots[1].Enabled = true;
        True(IdentifiesSlots(keyLoop.ValidateSlots(), "按键循环槽位 1", "药剂槽 1"), "启动也须检查旧配置冲突");
        True(keyLoop.UpdateSlot(0, key: string.Empty) is null && keyLoop.Slots[0].Key == string.Empty,
            "旧配置存在冲突时仍可清空键位");
        True(keyLoop.UpdateSlot(1, enabled: false) is null && !keyLoop.Slots[1].Enabled,
            "旧配置存在冲突时仍可停用槽位");

        True(potion.SetEnabled(false).Success && keyLoop.UpdateSlot(0, key: "1") is null && keyLoop.ValidateSlots() is null,
            "已停用工具的药剂槽不参与冲突检测");
        True(!potion.SetEnabled(true).Success && !potion.IsEnabled, "尝试启用药剂工具时必须检查新生效的槽位冲突");
        True(keyLoop.SetEnabled(false).Success && potion.SetEnabled(true).Success,
            "先停用循环即可启用药剂");
        True(!keyLoop.SetEnabled(true).Success && !keyLoop.IsEnabled, "尝试启用循环工具时同样检查冲突");
    }
    finally
    {
        keyLoop.OnShutdown();
        potion.OnShutdown();
        host.Hotkeys.UnregisterAll();
        host.Foreground.Dispose();
        host.Sound.Dispose();
        host.Notification.Dispose();
        host.Network.Dispose();
    }

    static bool IdentifiesSlots(string? message, string first, string second)
        => message is not null && message.Contains(first, StringComparison.Ordinal) &&
           message.Contains(second, StringComparison.Ordinal);
}));

static void HideoutCommandRoundTrip()
{
    var source = new HideoutTool();
    source.LoadSettings(JsonSerializer.SerializeToElement(new
    {
        enabled = true,
        hotkey = "F4",
        command = "/menagerie",
    }));

    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream))
        source.SaveSettings(writer);
    var restored = new HideoutTool();
    using var document = JsonDocument.Parse(stream.ToArray());
    restored.LoadSettings(document.RootElement);

    Equal(true, restored.IsEnabled, "Hideout 启用状态往返失败");
    Equal("F4", restored.Hotkey, "Hideout 热键往返失败");
    Equal("/menagerie", restored.Command, "Hideout 自定义命令往返失败");
    restored.SetCommand("   ");
    Equal(SettingsDefaults.HideoutCommand, restored.Command, "空命令必须回退 /hideout");
}

static void Mode3AlterationDecisionMatrix()
{
    Equal(FlowRoute.Next(Currency.Regal), CraftDecisions.AfterAlteration(2, 2, 2), "两词缀达阈值应去富豪");
    Equal(FlowRoute.Repeat, CraftDecisions.AfterAlteration(2, 1, 2), "两词缀不足阈值应继续改造");
    Equal(FlowRoute.Next(Currency.Augmentation), CraftDecisions.AfterAlteration(1, 1, 2), "一词缀有命中应增幅");
    Equal(FlowRoute.Repeat, CraftDecisions.AfterAlteration(1, 0, 2), "一词缀无命中应继续改造");
}

static void Mode3TransmutationDecisionMatrix()
{
    Equal(FlowRoute.Repeat,
        CraftDecisions.AfterTransmutation(0, 1, 0, false),
        "零词缀时即使名称命中且阈值为零也应进入改造");
    Equal(FlowRoute.Next(Currency.Regal),
        CraftDecisions.AfterTransmutation(2, 2, 2, false),
        "蜕变直接得到两条达标词缀时必须跳过改造并进入富豪");
    Equal(FlowRoute.Next(Currency.Augmentation),
        CraftDecisions.AfterTransmutation(1, 1, 2, false),
        "蜕变直接得到单条命中词缀时必须跳过改造并进入增幅");
    Equal(FlowRoute.Repeat,
        CraftDecisions.AfterTransmutation(2, 1, 2, false),
        "蜕变得到两条但命中不足时才应进入改造");
    Equal(FlowRoute.Repeat,
        CraftDecisions.AfterTransmutation(2, 2, 2, true),
        "蜕变命中排除词缀时必须进入改造，不能直接富豪");
}

static void Mode3AugmentationAlwaysProceedsToRegal()
{
    Equal(FlowRoute.Next(Currency.Regal), CraftDecisions.AfterAugmentation(2, 2), "增幅达阈值必须去富豪");
    Equal(FlowRoute.Next(Currency.Regal), CraftDecisions.AfterAugmentation(3, 2), "即使已满足最终命中也不能在富豪前成功");
    Equal(FlowRoute.Next(Currency.Alteration), CraftDecisions.AfterAugmentation(1, 2), "增幅不足阈值应继续改造");
}

static void Mode3StartDecisionMatrix()
{
    Equal(FlowRoute.Next(Currency.Transmutation), CraftDecisions.BeforeMode3(ItemRarity.Normal),
        "普通物品应直接进入蜕变阶段");
    Equal(FlowRoute.Next(Currency.Scouring), CraftDecisions.BeforeMode3(ItemRarity.Magic),
        "魔法物品应先重铸");
    Equal(FlowRoute.Next(Currency.Scouring), CraftDecisions.BeforeMode3(ItemRarity.Rare),
        "稀有物品应先重铸");
    Equal(FlowRoute.Stop, CraftDecisions.BeforeMode3(ItemRarity.Unique),
        "传奇物品必须停止");
    Equal(FlowRoute.Stop, CraftDecisions.BeforeMode3(ItemRarity.Unknown),
        "未知稀有度必须停止");
}

static void Mode3DiagnosticCapturePolicy()
{
    True(CraftDecisions.ShouldCaptureMode3Miss(2, 1, 2, false),
        "两词缀但命中不足时应保存诊断样本");
    False(CraftDecisions.ShouldCaptureMode3Miss(2, 2, 2, false),
        "达到阈值时不得保存误报样本");
    False(CraftDecisions.ShouldCaptureMode3Miss(1, 1, 2, false),
        "一词缀进入增幅分支，不属于本次漏判诊断范围");
    False(CraftDecisions.ShouldCaptureMode3Miss(2, 1, 2, true),
        "排除词缀已有明确继续原因，不属于疑似漏判");
}

static void SingleCurrencyUsesOnePrimaryHit()
{
    foreach (var (primary, secondary) in new[] { (0, 2), (3, 3), (1, 0) })
    {
        var rules = Rules("生命");
        rules.PrimaryHitCount = primary; rules.SecondaryHitCount = secondary;
        rules.SecondaryAffixes.Add(new AffixRule { Text = "抗性" });
        True(rules.Validate().Ok, "旧单通货数量不能改变新的一命中规则");
        var snapshot = rules.CreateSnapshot();
        Equal(1, snapshot.RequiredPrimaryHits, "实际执行快照必须固定主1");
        Equal(0, snapshot.RequiredSecondaryHits, "实际执行快照必须固定次0");
        Equal(1, snapshot.PrimaryHitCount, "实际执行快照主数量固定1");
        Equal(0, snapshot.SecondaryHitCount, "实际执行快照次数量固定0");
        Equal(primary, rules.PrimaryHitCount, "源装备共享主数量保持");
        Equal(secondary, rules.SecondaryHitCount, "源装备共享次数量保持");
        True(new AffixCheckResult { PrimaryHits = 1 }.MeetsFinalRules(rules), "主池任意一条应成功");
        False(new AffixCheckResult { PrimaryHits = 0, SecondaryHits = 2 }.MeetsFinalRules(rules), "次池不能代替主池目标");
        False(new AffixCheckResult { PrimaryHits = 1, HasExclude = true }.MeetsFinalRules(rules), "排除仍必须使终检失败");
    }
}

static void MultiCurrencyLimitsAreCheckedAtStart()
{
    var rules = new CraftRules();
    foreach (var text in new[] { "生命", "护甲", "闪避" }) rules.PrimaryAffixes.Add(new AffixRule { Text = text });
    foreach (var text in new[] { "火抗", "冰抗", "电抗" }) rules.SecondaryAffixes.Add(new AffixRule { Text = text });
    foreach (var mode in new[] { CraftMode.AltAug, CraftMode.AltAugRegal })
    {
        rules.Mode = mode;
        rules.PrimaryHitCount = 3; rules.SecondaryHitCount = 3;
        False(rules.Validate().Ok, "3+3 必须在启动校验拒绝");
        rules.PrimaryHitCount = 1; rules.SecondaryHitCount = 1;
        True(rules.Validate().Ok, "1+1 仍能通过原启动校验");
        rules.PrimaryHitCount = 3; rules.SecondaryHitCount = 0;
        Equal(mode == CraftMode.AltAugRegal, rules.Validate().Ok, "Mode2 上限2、Mode3 上限3保持");
    }
}

static void ClipboardItemHeaderValidation()
{
    True(ClipboardHelper.IsItemText("物品类别: 弓\n稀 有 度: 稀有"), "中文物品头应被接受");
    True(ClipboardHelper.IsItemText("\r\nItem Class: Bows\nRarity: Rare"), "英文物品头应被接受");
    False(ClipboardHelper.IsItemText("这是一段来自其他应用的旧文本"), "普通文本不得进入物品判定");
}

static void CraftClickIntervalSemantics()
{
    Equal(150, InputSimulator.CalculateRemainingClickDelay(200, 50), "已过 50ms 时应再等 150ms");
    Equal(0, InputSimulator.CalculateRemainingClickDelay(200, 250), "已超过间隔时不应额外等待");
    Equal(0, InputSimulator.CalculateRemainingClickDelay(0, 0), "零间隔不得产生负等待");
}

static void ClickerTopLeftSafetyZone()
{
    True(InputSimulator.IsInClickerSafetyZone(0, 0), "主屏左上角必须触发安全停止");
    True(InputSimulator.IsInClickerSafetyZone(100, 200), "安全区边界必须触发安全停止");
    False(InputSimulator.IsInClickerSafetyZone(101, 200), "安全区右侧不得误停");
    False(InputSimulator.IsInClickerSafetyZone(100, 201), "安全区下方不得误停");
    False(InputSimulator.IsInClickerSafetyZone(-1, 0), "左侧副屏坐标不得视为主屏左上角");
}

static void ToolPagesUseHotkeysForRuntimeStart()
{
    var root = FindProjectRoot();
    var clicker = File.ReadAllText(Path.Combine(root, "Tools", "Clicker", "ClickerPage.xaml"));
    var keyLoop = File.ReadAllText(Path.Combine(root, "Tools", "KeyLoop", "KeyLoopPage.xaml"));
    False(clicker.Contains("x:Name=\"ToggleButton\"", StringComparison.Ordinal),
        "Clicker 页面不应保留底部启停按钮");
    False(keyLoop.Contains("x:Name=\"ToggleButton\"", StringComparison.Ordinal),
        "KeyLoop 页面不应保留底部启停按钮");
    True(clicker.Contains("x:Name=\"HotkeyHint\"", StringComparison.Ordinal),
        "Clicker 页面必须保留当前切换/按住热键值");
    True(keyLoop.Contains("x:Name=\"HotkeyText\"", StringComparison.Ordinal),
        "KeyLoop 页面必须保留当前启停热键值");
}

static void SwitchStyleContainsMotionAnimation()
{
    var root = FindProjectRoot();
    var theme = File.ReadAllText(Path.Combine(root, "Themes", "DefaultTheme.xaml"));
    var animation = File.ReadAllText(Path.Combine(root, "Themes", "SwitchVisualStateManager.cs"));
    True(theme.Contains("ThumbTransform", StringComparison.Ordinal), "滑块圆点必须使用可动画位移");
    True(animation.Contains("DoubleAnimation", StringComparison.Ordinal) &&
         animation.Contains("TranslateTransform.XProperty", StringComparison.Ordinal), "滑块必须包含位置动画");
    True(theme.Contains("CheckedTrack", StringComparison.Ordinal) &&
         animation.Contains("UIElement.OpacityProperty", StringComparison.Ordinal), "轨道必须保留使用当前配色的动画过渡");
    True(theme.Contains("CubicEase", StringComparison.Ordinal) &&
         animation.Contains("EasingFunction", StringComparison.Ordinal), "滑块移动必须使用缓动而非线性跳变");
}

static void HotkeyRegistrationOverrideStaysTestOnly()
{
    var root = FindProjectRoot();
    var separator = Path.DirectorySeparatorChar;

    static int Occurrences(string text, string token)
    {
        var count = 0;
        for (var index = text.IndexOf(token, StringComparison.Ordinal); index >= 0;
             index = text.IndexOf(token, index + token.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    var files = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
        .Where(path => !path.Contains($"{separator}obj{separator}", StringComparison.OrdinalIgnoreCase) &&
                       !path.Contains($"{separator}bin{separator}", StringComparison.OrdinalIgnoreCase))
        .Select(path => (Relative: Path.GetRelativePath(root, path).Replace('\\', '/'), Text: File.ReadAllText(path)))
        .Where(entry => entry.Text.Contains("RegistrationOverride", StringComparison.Ordinal))
        .ToArray();

    var production = files.Where(entry => !entry.Relative.StartsWith("Tests/", StringComparison.Ordinal)).ToArray();
    Equal(1, production.Length,
        "注册器替换钩子只能留在热键管理器里，生产代码出现第二处就说明测试钩子扩散了");
    Equal("Services/HotkeyManager.cs", production[0].Relative,
        "注册器替换钩子必须留在热键管理器，不能搬到别的服务");
    Equal(2, Occurrences(production[0].Text, "RegistrationOverride"),
        "生产代码只允许声明与读取各一处，出现赋值即视为测试钩子泄漏");
    True(files.Any(entry => entry.Relative.StartsWith("Tests/", StringComparison.Ordinal)),
        "必须有用例真正使用它，否则这个钩子没有存在价值");
}

static void HarvestAsyncUsesAreaSlotAndLoop()
{
    var root = FindProjectRoot();
    var engine = File.ReadAllText(Path.Combine(root, "Tools", "Craft", "CraftRun.cs"));
    var start = engine.IndexOf("private async Task HarvestAsync", StringComparison.Ordinal);
    var end = engine.IndexOf("private Task ClickHarvestBenchAsync", StringComparison.Ordinal);
    True(start >= 0 && end > start, "必须能定位 HarvestAsync 方法体");
    var body = engine[start..end];
    True(body.Contains("HarvestLoop.RunAsync(", StringComparison.Ordinal),
        "庄园工艺循环必须复用 Core 的判定骨架，否则用例覆盖不到实际执行路径");
    True(body.Contains("CopyWithRetryAsync(\"庄园工艺\", CraftSlot.HarvestArea", StringComparison.Ordinal),
        "庄园工艺必须复制工艺区域槽位");
    False(body.Contains("CraftSlot.Item", StringComparison.Ordinal),
        "庄园工艺不得复用背包里的装备槽位");
}

static void SettingsHotkeyCaptureIsSymmetric()
{
    var root = FindProjectRoot();
    var session = File.ReadAllText(Path.Combine(root, "Host", "HotkeyCaptureSession.cs"));
    var page = File.ReadAllText(Path.Combine(root, "Tools", "Settings", "SettingsPage.xaml.cs"));
    True(page.Contains("BeginHotkeyCapture", StringComparison.Ordinal) &&
         session.Contains("host.Hotkeys.UnregisterAll()", StringComparison.Ordinal),
        "开始捕获时必须暂停已注册热键");
    True(page.Contains("EndHotkeyCapture", StringComparison.Ordinal) &&
         session.Contains("host.Hotkeys.ReRegister(host.BuildHotkeyRequests())", StringComparison.Ordinal),
        "结束或取消捕获时必须恢复当前热键集合");
    True(page.Contains("CancelCaptureBecauseWindowInactive", StringComparison.Ordinal) &&
         page.Contains("DeactivatePage", StringComparison.Ordinal),
        "切页、隐藏或失焦时必须结束捕获并恢复热键");
    True(page.Contains("ShowCaptureStatus", StringComparison.Ordinal) &&
         page.Contains("HideResult", StringComparison.Ordinal),
        "捕获状态与历史结果必须有明确生命周期");
}

static void StartupTimingMarkersCoverFirstRender()
{
    var root = FindProjectRoot();
    var app = File.ReadAllText(Path.Combine(root, "App.xaml.cs"));
    var craftPage = File.ReadAllText(Path.Combine(root, "Tools", "Craft", "CraftPage.xaml.cs"));
    True(app.Contains("主窗口首帧完成", StringComparison.Ordinal), "启动日志必须覆盖主窗口首帧");
    True(app.Contains("热键注册完成", StringComparison.Ordinal), "启动日志必须覆盖热键注册");
    True(craftPage.Contains("Craft 首次页面初始化完成", StringComparison.Ordinal),
        "启动日志必须单独记录 Craft 首次页面耗时");
}

static void StartupProfilesRequireOwnedCopy()
{
    var root = Path.Combine(AppContext.BaseDirectory, "profile-guard-fixture");
    try
    {
        var allowed = Path.Combine(root, "验证记录", "启动性能", "副本");
        Directory.CreateDirectory(allowed);
        False(StartupPerformance.IsIsolatedProfileDirectory(allowed), "没有标记的副本不得测量");
        var markerPath = Path.Combine(allowed, ".shike-output.json");
        File.WriteAllText(markerPath, "{\"schemaVersion\":1,\"purpose\":\"启动性能副本\"}", new UTF8Encoding(true));
        True(StartupPerformance.IsIsolatedProfileDirectory(allowed), "正确用途的隔离副本应允许测量");
        File.WriteAllText(markerPath, "{\"schemaVersion\":1,\"purpose\":\"发布\"}");
        False(StartupPerformance.IsIsolatedProfileDirectory(allowed), "发布目录用途不允许测量");
        File.WriteAllText(markerPath, "not-json");
        False(StartupPerformance.IsIsolatedProfileDirectory(allowed), "损坏标记不允许测量");
        File.WriteAllText(Path.Combine(root, ".shike-output.json"), "{\"schemaVersion\":1,\"purpose\":\"启动性能副本\"}");
        False(StartupPerformance.IsIsolatedProfileDirectory(root), "仅复制标记不能在日常目录开启测量");
    }
    finally
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }
}

static void LazyNotificationLifecycleIsSafe()
{
    RunInSta(() =>
    {
        var before = PresentationSource.CurrentSources.Cast<PresentationSource>().ToHashSet();
        var notification = new NotificationService();
        notification.Hide(); // 从未显示也可以隐藏和清理。
        notification.Show("首次通知");
        var overlay = PresentationSource.CurrentSources.Cast<PresentationSource>()
            .Where(source => !before.Contains(source)).Select(source => source.RootVisual).OfType<Window>().Single();
        True(overlay.IsVisible, "首次通知必须真正显示");
        notification.Hide();
        False(overlay.IsVisible, "隐藏后不能继续显示通知");
        notification.Show("第二次通知");
        True(overlay.IsVisible, "隐藏后仍能显示下一条通知");
        True(overlay.ShowActivated == false && overlay.ShowInTaskbar == false && overlay.Topmost,
            "通知不能抢焦点或进入任务栏，仍须置顶");
        True(Task.Run(() => notification.Show("退出前排队的通知")).Wait(TimeSpan.FromSeconds(1)),
            "后台通知不得等待 UI 线程");
        notification.Dispose();
        notification.Dispose();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { },
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        False(overlay.IsVisible, "退出后的排队通知不能复活窗口");
        notification.Show("退出后的通知");
        False(PresentationSource.CurrentSources.Cast<PresentationSource>().Any(source => !before.Contains(source)),
            "退出必须释放通知窗口句柄");
        using var neverShown = new NotificationService();
        neverShown.Hide();
    });
}

static void Mode1ItemStateChangeDetection()
{
    const string baseline = "物品类别: 弓\r\n稀 有 度: 魔法\r\n物理伤害: 10-20\r\n";
    const string sameWithDifferentLineEndings = "  物品类别: 弓\n稀 有 度: 魔法\n物理伤害: 10-20  ";
    const string changed = "物品类别: 弓\n稀 有 度: 魔法\n物理伤害: 11-21";

    False(CraftStateSync.HasItemStateChanged(baseline, sameWithDifferentLineEndings),
        "仅换行和首尾空白不应被误认为服务器状态变化");
    True(CraftStateSync.HasItemStateChanged(baseline, changed),
        "任一物品字段改变都应解除 Mode1 状态门禁");
    False(CraftStateSync.HasItemStateChanged(baseline, ""),
        "空剪贴板不得解除 Mode1 状态门禁");
}

static void Mode1StateSyncTimeoutPolicy()
{
    Equal(900, CraftStateSync.CalculateChangeTimeoutMs(33), "33ms 正常配置应保留 900ms 异常重试窗口");
    Equal(900, CraftStateSync.CalculateChangeTimeoutMs(-1), "异常负数配置不得缩短安全窗口");
    Equal(1300, CraftStateSync.CalculateChangeTimeoutMs(800), "较高延迟应得到额外同步窗口");
}

static void CurrencyTransitionMatrix()
{
    var normal = new CraftItemState(ItemRarity.Normal, 0);
    var magic1 = new CraftItemState(ItemRarity.Magic, 1);
    var magic2 = new CraftItemState(ItemRarity.Magic, 2);
    var rare3 = new CraftItemState(ItemRarity.Rare, 3);
    var rare4 = new CraftItemState(ItemRarity.Rare, 4);

    True(CraftStateSync.CheckTransition(CraftCurrencyOperation.Alteration, magic1, magic2, true).Accepted,
        "改造应接受魔法→魔法且文本已变化");
    False(CraftStateSync.CheckTransition(CraftCurrencyOperation.Alteration, magic1, magic1, false).Accepted,
        "文本未变时不得确认改造成功");
    True(CraftStateSync.CheckTransition(CraftCurrencyOperation.Augmentation, magic1, magic2, true).Accepted,
        "增幅必须把一条魔法词缀变为两条");
    False(CraftStateSync.CheckTransition(CraftCurrencyOperation.Augmentation, magic2, magic2, true).Accepted,
        "已有两条词缀时不得误认为增幅成功");
    True(CraftStateSync.CheckTransition(CraftCurrencyOperation.Scouring, rare4, normal, true).Accepted,
        "重铸必须转为零显式词缀的普通物品");
    True(CraftStateSync.CheckTransition(CraftCurrencyOperation.Transmutation, normal, magic1, true).Accepted,
        "蜕变必须把普通物品转为魔法物品");
    True(CraftStateSync.CheckTransition(CraftCurrencyOperation.Alchemy, normal, rare4, true).Accepted,
        "点金必须把普通物品转为稀有物品");
    True(CraftStateSync.CheckTransition(CraftCurrencyOperation.Regal, magic2, rare3, true).Accepted,
        "富豪必须把魔法物品转为稀有并增加一条词缀");
    False(CraftStateSync.CheckTransition(CraftCurrencyOperation.Regal, magic2, rare4, true).Accepted,
        "富豪词缀数跳变异常不得通过");
    True(CraftStateSync.CheckTransition(CraftCurrencyOperation.Exalted, rare3, rare4, true).Accepted,
        "崇高必须在稀有物品上增加一条词缀");
}

static void HoldHotkeyKeepsModifiers()
{
    var parsed = HotkeyParser.ParseHold("Ctrl+F11") ?? throw new InvalidOperationException("Ctrl+F11 应可解析");
    Equal(HotkeyParser.MOD_CONTROL, parsed.Modifiers, "Hold 不得丢失 Ctrl 修饰键");
    Equal((ushort)0x7A, parsed.Vk, "F11 VK 错误");
    True(HotkeyParser.ParseHold("A+B") is null, "两个主键组成的 chord 应被拒绝");
}

static void HoldSupportsStandaloneModifier()
{
    var control = HotkeyParser.ParseHold("Ctrl") ?? throw new InvalidOperationException("独立 Ctrl 应可解析为 Hold");
    Equal((uint)0, control.Modifiers, "独立 Ctrl 不应同时要求自身作为修饰键");
    Equal((ushort)0x11, control.Vk, "独立 Ctrl 应映射到通用 VK_CONTROL");
    True(HotkeyParser.Parse("Ctrl") is null, "Toggle 独立修饰键仍应拒绝");
}

static void ModifierStateSupportsLeftAndRightKeys()
{
    True(HotkeyParser.AreModifiersPressed(HotkeyParser.MOD_CONTROL, vk => vk == 0xA2), "左 Ctrl 应满足 Control");
    True(HotkeyParser.AreModifiersPressed(HotkeyParser.MOD_CONTROL, vk => vk == 0xA3), "右 Ctrl 应满足 Control");
    False(HotkeyParser.AreModifiersPressed(HotkeyParser.MOD_CONTROL | HotkeyParser.MOD_SHIFT, vk => vk == 0xA2),
        "缺少 Shift 时组合修饰键不得满足");
}

static void HotkeyManagerEnforcesForegroundPolicy()
{
    var foreground = false;
    var invoked = 0;
    var rejected = 0;
    var manager = new HotkeyManager(() => foreground);
    var guarded = new HotkeyRequest
    {
        Key = "F5",
        DisplayName = "受保护操作",
        CheckForeground = true,
        Mode = HotkeyMode.Toggle,
        Handler = () => invoked++,
        ForegroundRejectedHandler = () => rejected++,
    };

    False(manager.TryInvoke(guarded), "非目标前台必须拦截受保护热键");
    Equal(0, invoked, "被拦截热键不得执行主回调");
    Equal(1, rejected, "被拦截热键应执行可选拒绝回调");

    foreground = true;
    True(manager.TryInvoke(guarded), "目标前台应放行受保护热键");
    Equal(1, invoked, "放行后应执行一次主回调");

    foreground = false;
    var unguarded = new HotkeyRequest
    {
        Key = "F6",
        DisplayName = "停止操作",
        CheckForeground = false,
        Mode = HotkeyMode.Toggle,
        Handler = () => invoked++,
    };
    True(manager.TryInvoke(unguarded), "停止类热键不得受前台限制");
    Equal(2, invoked, "停止类热键应在非目标前台执行");

    var failingDetector = new HotkeyManager(() => throw new InvalidOperationException("模拟检测失败"));
    False(failingDetector.TryInvoke(guarded), "前台检测异常必须 fail-closed");
}

static void UnregisteredHotkeysDiscardQueuedCallbacks()
{
    var pending = new Queue<Action>();
    var events = new List<string>();
    var manager = new HotkeyManager(() => true, pending.Enqueue);
    manager.QueueHookCallback(() => events.Add("旧按下"));
    manager.QueueHookCallback(() => events.Add("旧释放"));
    manager.UnregisterAll(); // 未注册原生热键，不调用键盘钩子或发送输入。
    manager.QueueHookCallback(() => events.Add("新按下"));
    manager.QueueHookCallback(() => events.Add("新释放"));
    while (pending.TryDequeue(out var callback)) callback();
    Equal(2, events.Count, "旧回调不能在重注册或捕获阶段重新触发功能");
    Equal("新按下", events[0], "有效按下顺序不能丢失");
    Equal("新释放", events[1], "有效释放必须跟随有效按下");

    manager.QueueHookCallback(() => events.Add("退出后旧事件"));
    manager.UnregisterAll();
    manager.UnregisterAll();
    while (pending.TryDequeue(out var callback)) callback();
    Equal(2, events.Count, "连续注销同样不能恢复旧事件");

    var holdRunning = false;
    var releases = 0;
    var holdRequest = new HotkeyRequest
    {
        Key = "F11",
        DisplayName = "虚拟按住操作",
        CheckForeground = false,
        Mode = HotkeyMode.Hold,
        Handler = () => holdRunning = true,
        ReleaseHandler = () => { holdRunning = false; releases++; },
    };
    manager.QueueHoldCallback(holdRequest, start: true);
    pending.Dequeue()();
    True(holdRunning, "有效按下已经执行时必须记住待释放操作");
    manager.QueueHoldCallback(holdRequest, start: false);
    manager.UnregisterAll();
    False(holdRunning, "松开已排队但尚未执行时，注销仍须同步释放实际运行操作");
    Equal(1, releases, "注销应释放一次");
    while (pending.TryDequeue(out var callback)) callback();
    Equal(1, releases, "失效的松开事件不得再次释放");

    manager.QueueHoldCallback(holdRequest, start: true);
    manager.QueueHoldCallback(holdRequest, start: false);
    while (pending.TryDequeue(out var callback)) callback();
    False(holdRunning, "同一批次有效按下与松开必须依次执行");
    Equal(2, releases, "新批次有效松开应保留");
}

static void RuntimeFailuresReachTopmostNotification()
{
    var messages = new List<string>();
    var manager = new HotkeyManager(() => true);
    manager.RuntimeErrorOccurred += messages.Add;
    var throwingRequest = new HotkeyRequest
    {
        Key = "F5",
        DisplayName = "测试运行操作",
        CheckForeground = true,
        Mode = HotkeyMode.Toggle,
        Handler = () => throw new InvalidOperationException("模拟执行失败"),
    };

    False(manager.TryInvoke(throwingRequest), "热键回调异常必须转换为安全失败");
    Equal(1, messages.Count, "热键回调异常必须上报一次");
    True(messages[0].Contains("测试运行操作执行失败", StringComparison.Ordinal),
        "运行错误必须指出失败功能和阶段");

    var detectorMessages = new List<string>();
    var failingDetector = new HotkeyManager(() => throw new InvalidOperationException("模拟前台检测失败"));
    failingDetector.RuntimeErrorOccurred += detectorMessages.Add;
    False(failingDetector.TryInvoke(throwingRequest), "前台检测异常必须阻止功能运行");
    Equal(1, detectorMessages.Count, "前台检测异常必须上报一次");
    True(detectorMessages[0].Contains("前台检查失败", StringComparison.Ordinal),
        "前台检测错误必须与普通非游戏前台静默拦截区分");

    var root = FindProjectRoot();
    var host = File.ReadAllText(Path.Combine(root, "Host", "ToolHost.cs"));
    var hideout = File.ReadAllText(Path.Combine(root, "Tools", "Hideout", "HideoutTool.cs"));
    var notification = File.ReadAllText(Path.Combine(root, "Services", "NotificationService.cs"));
    True(host.Contains("Hotkeys.RuntimeErrorOccurred += Notification.ShowError", StringComparison.Ordinal),
        "宿主必须把热键运行异常接到置顶错误服务");
    True(hideout.Contains("Notification.ShowError", StringComparison.Ordinal),
        "一键回城输入异常不得继续静默吞掉");
    True(notification.Contains("MB_TOPMOST", StringComparison.Ordinal) &&
         notification.Contains("MB_SETFOREGROUND", StringComparison.Ordinal),
        "运行错误服务必须请求置顶和前台显示");
}

static void EmptyTargetProcessIsNotForeground()
{
    var detector = new ForegroundDetector { TargetProcess = "" };
    False(detector.IsTargetForeground(), "空目标不得允许危险输入");
}

static void SettingsDetectsSemanticHotkeyConflicts()
{
    var hotkeys = new HotkeySettings(
        "Ctrl+Alt+F5", "Alt+Ctrl+F5", "F7", "F8", "F11", "F9", "F2");
    var errors = SettingsValidation.ValidateHotkeys(hotkeys);
    True(errors.Any(error => error.Contains("与多个功能冲突", StringComparison.Ordinal) &&
                             error.Contains("启动洗装", StringComparison.Ordinal) &&
                             error.Contains("停止洗装", StringComparison.Ordinal) &&
                             error.Contains("更换重复的热键", StringComparison.Ordinal)),
        "修饰键顺序不同的同一触发器必须判为冲突");

    var standaloneToggle = hotkeys with { CraftStart = "Ctrl", CraftStop = "F6" };
    True(SettingsValidation.ValidateHotkeys(standaloneToggle)
            .Any(error => error.Contains("启动洗装", StringComparison.Ordinal)),
        "Toggle 不得接受独立修饰键");

    var standaloneHold = hotkeys with
    {
        CraftStart = "F5",
        CraftStop = "F6",
        ClickerHold = "Ctrl",
    };
    Equal(0, SettingsValidation.ValidateHotkeys(standaloneHold).Count,
        "连点器 Hold 应允许独立修饰键");
}

static void NewHotkeyClearsSemanticConflicts()
{
    var requested = new HotkeySettings(
        "Control+Alt+F5", "Alt+Ctrl+F5", "ctrl+alt+f5", "F8", "F11", "F9", "F2");
    var result = HotkeyConflictResolver.Resolve(requested, "coordinate");
    Equal("ctrl+alt+f5", result.Hotkeys.Coordinate, "必须保留当前录入项");
    Equal(string.Empty, result.Hotkeys.CraftStart, "不同别名的相同触发器必须清空");
    Equal(string.Empty, result.Hotkeys.CraftStop, "同一触发器的所有旧绑定都必须清空");
    Equal(2, result.ClearedNames.Count, "必须反馈全部被清空的旧项");
    True(result.ClearedNames.Contains("启动洗装") && result.ClearedNames.Contains("停止洗装"),
        "反馈必须指出受影响功能");
    Equal("F11", result.Hotkeys.ClickerHold, "无冲突绑定不得被清空");
    Equal("Control+Alt+F5", requested.CraftStart, "解析候选不得修改原始快照");
    Equal(0, SettingsValidation.ValidateHotkeys(result.Hotkeys).Count, "清空后必须是合法热键集合");
}

static void HotkeysSupportReassignmentAndClearing()
{
    var defaults = new HotkeySettings("F5", "F6", "F7", "F8", "F11", "F9", "F2");
    foreach (var target in defaults.GetEntries())
    {
        foreach (var owner in defaults.GetEntries().Where(entry => entry.Id != target.Id))
        {
            var result = HotkeyConflictResolver.Resolve(defaults.WithKey(target.Id, owner.Key), target.Id);
            Equal(owner.Key, result.Hotkeys.GetEntries().Single(entry => entry.Id == target.Id).Key,
                $"{target.Name}应取得{owner.Name}原有按键");
            Equal(string.Empty, result.Hotkeys.GetEntries().Single(entry => entry.Id == owner.Id).Key,
                $"{owner.Name}旧绑定必须清空");
            Equal(1, result.ClearedNames.Count, "一次普通覆盖应只清空一个旧项");
            foreach (var unchanged in defaults.GetEntries().Where(entry => entry.Id != target.Id && entry.Id != owner.Id))
                Equal(unchanged.Key, result.Hotkeys.GetEntries().Single(entry => entry.Id == unchanged.Id).Key,
                    $"{unchanged.Name}必须保持不变");
            Equal(0, SettingsValidation.ValidateHotkeys(result.Hotkeys).Count, "Toggle 与 Hold 覆盖后都应合法");
        }

        var cleared = HotkeyConflictResolver.Resolve(defaults.WithKey(target.Id, string.Empty), target.Id);
        Equal(0, cleared.ClearedNames.Count, "主动清空不得影响其他绑定");
        Equal(defaults.WithKey(target.Id, string.Empty), cleared.Hotkeys, "主动清空只能改变当前项");
    }
}

static void EmptyHotkeysRoundTrip()
{
    RunInSta(() =>
    {
        var source = CreateSettingsFixture();
        source.Settings.LoadSettings(JsonSerializer.SerializeToElement(new
        {
            hotkeys = new { start = "", stop = "  ", coordinate = "" },
        }));
        source.Clicker.LoadSettings(JsonSerializer.SerializeToElement(new { hotkey = "", hold_hotkey = "  " }));
        source.KeyLoop.LoadSettings(JsonSerializer.SerializeToElement(new { hotkey = "" }));
        source.Hideout.ApplySharedSettings(true, "", "/menagerie");
        var empty = new HotkeySettings("", "", "", "", "", "", "");
        Equal(empty, source.Settings.CaptureDraft().Hotkeys, "运行时必须接受全部显式空绑定");
        Equal(0, SettingsValidation.ValidateHotkeys(empty).Count, "空值不是非法热键或重复触发器");
        True(SettingsValidation.ValidateHotkeys(empty with { CraftStart = "not-a-key" }).Count > 0,
            "允许空值后仍须拒绝无法识别的非空按键");

        var restored = CreateSettingsFixture();
        restored.Settings.LoadSettings(SerializeToolSettings(source.Settings));
        restored.Clicker.LoadSettings(SerializeToolSettings(source.Clicker));
        restored.KeyLoop.LoadSettings(SerializeToolSettings(source.KeyLoop));
        restored.Hideout.LoadSettings(SerializeToolSettings(source.Hideout));
        Equal(empty, restored.Settings.CaptureDraft().Hotkeys, "模拟重启后七项都不得恢复默认热键");
        Equal("/menagerie", restored.Hideout.Command, "空热键不能改变回城命令");
        True(restored.Hideout.IsEnabled, "空热键不能改变工具启用状态");

        using var invalid = JsonDocument.Parse("{\"missing_type\":null}");
        Equal("F5", HotkeySetting.Read(invalid.RootElement, "missing", "F5"), "缺少字段仍需默认值");
        Equal("F6", HotkeySetting.Read(invalid.RootElement, "missing_type", "F6"), "非法字段类型仍需默认值");
    });
}

static void CraftRequiresValidStopHotkey()
{
    var craft = new CraftTool();
    foreach (var key in new[] { "", "  ", "Ctrl", "not-a-key" })
    {
        craft.HotkeyStop = key;
        var message = craft.ValidateStartHotkeys();
        True(message is not null && message.Contains("停止热键未绑定或无法识别", StringComparison.Ordinal) &&
             message.Contains("在设置中重新绑定", StringComparison.Ordinal), "停止键缺失或非法时应拒绝启动并提示到设置修改");
    }
    foreach (var key in new[] { "F6", "Ctrl+F6" })
    {
        craft.HotkeyStop = key;
        True(craft.ValidateStartHotkeys() is null, "有效停止键应通过启动检查");
    }
}

static void SettingsRejectsUnsafeValues()
{
    var draft = new SettingsDraft(
        new HotkeySettings("F5", "F6", "F7", "F8", "F11", "F9", "F2"),
        "..\\PathOfExile.exe", true, true, true, "..\\outside.mp3", false, false,
        true, "/hideout\n/exit", true, false, false);
    var errors = SettingsValidation.Validate(draft);
    True(errors.Any(error => error.Contains("目标进程", StringComparison.Ordinal)),
        "目标进程路径必须被拒绝");
    True(errors.Any(error => error.Contains("音效", StringComparison.Ordinal)),
        "音效目录穿越必须被拒绝");
    True(errors.Any(error => error.Contains("控制字符", StringComparison.Ordinal)),
        "回城命令换行必须被拒绝");
}

static void CtrlHoldClickerConflictsWithCraft()
{
    var safe = new SettingsDraft(
        new HotkeySettings("F5", "F6", "F7", "F8", "Ctrl", "F9", "F2"),
        "PathOfExile_x64.exe", true, true, true, "default_ding.wav", false, false,
        false, "/hideout", true, false, false);
    False(SettingsValidation.Validate(safe).Any(error => error.Contains("不能同时启用", StringComparison.Ordinal)),
        "连点器停用时允许预先配置 Ctrl 按住热键");

    var conflict = safe with { ClickerEnabled = true };
    True(SettingsValidation.Validate(conflict).Any(error => error.Contains("不能同时启用", StringComparison.Ordinal)),
        "Craft 与 Ctrl 按住连点同时启用时必须拒绝");

    var craft = new CraftTool();
    var clicker = new ClickerTool();
    clicker.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true, hold_hotkey = "Ctrl" }));
    var registry = new ToolRegistry();
    registry.Register(craft);
    registry.Register(clicker);
    True(ToolEnablement.ValidateCompatibility(registry.Tools)?.Contains("不能同时启用", StringComparison.Ordinal) == true,
        "运行时启用事务必须执行同一安全约束");

    var clickerOnly = new ToolRegistry();
    clickerOnly.Register(clicker);
    True(ToolEnablement.ValidateCompatibility(clickerOnly.Tools) is null,
        "未注册 Craft 的独立宿主不得产生虚假冲突");
}

static void HotkeyTransactionRollsBackOnFailure()
{
    var old = new HotkeySettings("F5", "F6", "F7", "F8", "F11", "F9", "F2");
    var candidate = HotkeyConflictResolver.Resolve(old with { KeyLoop = "F6" }, "keyloop").Hotkeys;
    var current = old;
    var attempts = 0;
    var result = HotkeySettingsTransaction.TryApply(
        old,
        candidate,
        value => current = value,
        () =>
        {
            attempts++;
            return current == candidate ? ["F6 被其他程序占用"] : [];
        });

    False(result.Success, "候选热键注册失败时事务不得成功");
    Equal(old, current, "注册失败后必须恢复全部旧热键字段");
    Equal(2, attempts, "失败后必须再次注册恢复的旧热键集合");
}

static void SettingsSaveFailureRestoresFullDraft()
{
    RunInSta(() =>
    {
        var fixture = CreateSettingsFixture();
        var previous = fixture.Settings.CaptureDraft();
        var resolution = HotkeyConflictResolver.Resolve(previous.Hotkeys with { KeyLoop = "F6" }, "keyloop");
        var candidate = previous with
        {
            Hotkeys = resolution.Hotkeys,
            TargetProcess = "PathOfExile_x64.exe",
            CraftSoundEnabled = false,
            HideoutCommand = "/menagerie",
        };
        var registerAttempts = 0;
        var saveAttempts = 0;
        SettingsDraft? persisted = null;
        var result = fixture.Settings.ApplyDraft(candidate,
            () => { registerAttempts++; return []; },
            () =>
            {
                saveAttempts++;
                if (saveAttempts == 1) throw new IOException("模拟新配置写入失败");
                persisted = fixture.Settings.CaptureDraft();
            });

        False(result.Success, "保存失败不得返回成功");
        Equal(previous, fixture.Settings.CaptureDraft(), "必须恢复包括被清空项在内的完整运行时设置");
        Equal(previous, persisted!, "恢复写入必须使用完整旧配置");
        Equal(2, registerAttempts, "保存失败后必须恢复旧热键注册");
        Equal(2, saveAttempts, "保存失败后必须尝试回写旧设置");
    });
}

static void SettingsRollbackFailureIsReported()
{
    RunInSta(() =>
    {
        var fixture = CreateSettingsFixture();
        var previous = fixture.Settings.CaptureDraft();
        var candidate = previous with { Hotkeys = previous.Hotkeys with { CraftStart = "F10" } };
        var registerAttempts = 0;
        var result = fixture.Settings.ApplyDraft(candidate,
            () =>
            {
                if (++registerAttempts > 1) throw new InvalidOperationException("模拟旧热键恢复异常");
                return [];
            },
            () => throw new IOException("模拟持续写入失败"));

        False(result.Success, "恢复异常必须作为设置失败返回");
        Equal(previous, fixture.Settings.CaptureDraft(), "注册和保存异常不能妨碍恢复旧字段");
        True(result.Message.Contains("旧热键恢复异常", StringComparison.Ordinal), "必须报告热键恢复异常");
        True(result.Message.Contains("旧设置回写失败", StringComparison.Ordinal), "必须报告持久化恢复失败");
    });
}

static void ToolEnablementSaveFailureRollsBack()
{
    foreach (var previous in new[] { false, true })
    {
        WithTempDirectory(directory =>
        {
            var tool = new ClickerTool();
            void Apply(bool value) => tool.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = value }));
            Apply(previous);
            var storage = new StorageService(directory);
            void Save() => storage.UpdateSettings(root => root["clicker"] = new JsonObject { ["enabled"] = tool.IsEnabled });
            Save();
            var path = Path.Combine(directory, "settings.json");
            var original = File.ReadAllText(path);
            var attributes = File.GetAttributes(path);
            var registered = previous;
            var registrationCalls = 0;
            var stopped = 0;
            IReadOnlyList<string> Register() { registered = tool.IsEnabled; registrationCalls++; return []; }
            try
            {
                File.SetAttributes(path, attributes | FileAttributes.ReadOnly);
                var result = ToolEnablement.TryApply(tool, !previous, Apply, () => stopped++, Save, () => null, Register);
                False(result.Success, "只读保存失败不能报告开关修改成功");
                Equal(previous, tool.IsEnabled, "保存失败必须恢复原启用状态");
                Equal(previous, registered, "恢复热键必须使用原启用状态");
                Equal(2, registrationCalls, "保存失败必须恢复旧热键集合");
                Equal(original, File.ReadAllText(path), "只读原文件必须保持原内容");
                Equal(previous ? 1 : 0, stopped, "已执行的停用不得自动恢复运行");
            }
            finally { File.SetAttributes(path, attributes); }
            var retry = ToolEnablement.TryApply(tool, !previous, Apply, () => stopped++, Save, () => null, Register);
            True(retry.Success, "解除只读后必须能再次保存开关");
            Equal(!previous, storage.LoadSettings()["clicker"]!["enabled"]!.GetValue<bool>(), "重试结果必须真实落盘");
        });
    }
}

static void ToolEnablementFailuresDoNotPersist()
{
    foreach (var stage in new[] { "compatibility", "registration", "stop" })
    {
        var tool = new ClickerTool();
        var previous = stage == "stop";
        void Apply(bool value) => tool.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = value }));
        Apply(previous);
        var registrations = 0;
        var saves = 0;
        var result = ToolEnablement.TryApply(tool, !previous, Apply,
            () => throw new InvalidOperationException("模拟停止失败"),
            () => saves++,
            () => stage == "compatibility" ? "模拟安全冲突" : null,
            () => ++registrations == 1 && stage == "registration" ? ["模拟系统占用"] : []);
        False(result.Success, $"{stage}失败不得返回成功");
        Equal(previous, tool.IsEnabled, $"{stage}失败必须恢复原开关");
        Equal(0, saves, "前置操作失败不能写入新设置");
        Equal(stage == "compatibility" ? 0 : 2, registrations, "只恢复已尝试变更的热键注册");
    }
}

static void ToolEnablementRollbackFailureIsReported()
{
    var tool = new ClickerTool();
    var registrations = 0;
    var result = ToolEnablement.TryApply(tool, true,
        value => tool.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = value })),
        () => { }, () => throw new IOException("模拟保存失败"), () => null,
        () => ++registrations > 1 ? ["模拟旧热键恢复失败"] : []);
    False(result.Success, "恢复失败不能返回成功");
    False(tool.IsEnabled, "恢复注册失败仍须恢复运行时开关字段");
    True(result.Message.Contains("已尝试恢复", StringComparison.Ordinal) &&
         result.Message.Contains("旧热键恢复失败", StringComparison.Ordinal), "必须明确恢复失败");
    False(result.Message.Contains("已恢复原启用配置", StringComparison.Ordinal), "不能误报完整恢复成功");
}

static void HideoutCommandFailuresPreservePrevious()
{
    var tool = new HideoutTool();
    tool.SetCommand("/menagerie");
    var saves = 0;
    foreach (var invalid in new[] { "/hideout\n/exit", "/hideout\t", new string('a', 201) })
    {
        Throws<ArgumentException>(() => tool.SetCommand(invalid, () => saves++), "非法命令必须在持久化前拒绝");
        Equal("/menagerie", tool.Command, "非法输入不能污染运行时命令");
    }
    Equal(0, saves, "非法命令不得执行任何保存");
    Throws<IOException>(() => tool.SetCommand("/hideout", () => throw new IOException("模拟保存失败")),
        "保存失败须交给页面显示");
    Equal("/menagerie", tool.Command, "持久化失败必须恢复原命令");
    tool.SetCommand(" /hideout ", () => saves++);
    Equal("/hideout", tool.Command, "合法命令仍按原约定去除首尾空格");
    Equal(1, saves, "合法重试应能保存一次");
}

static void AutoDetectedTargetSaveFailureRollsBack()
{
    RunInSta(() =>
    {
        var fixture = CreateSettingsFixture();
        var previous = fixture.Settings.CaptureDraft().TargetProcess;
        Throws<IOException>(() => fixture.Settings.ApplyDetectedTarget("PathOfExile_x64.exe",
            () => throw new IOException("模拟自动检测保存失败")), "保存失败必须上报");
        Equal(previous, fixture.Settings.CaptureDraft().TargetProcess, "保存失败不能提前改变前台目标");
        string? persisted = null;
        fixture.Settings.ApplyDetectedTarget("PathOfExile_x64.exe", () => persisted = fixture.Settings.CaptureDraft().TargetProcess);
        Equal("PathOfExile_x64.exe", persisted!, "合法重试应同步目标设置");
    });
}

static void SettingsToolHostSectionRoundTrip()
{
    RunInSta(() =>
    {
        var craft = new CraftTool();
        var clicker = new ClickerTool();
        var keyLoop = new KeyLoopTool();
        var hideout = new HideoutTool();
        var settingsTool = new SettingsTool(craft, clicker, keyLoop, hideout);
        var registry = new ToolRegistry();
        registry.Register(craft);
        registry.Register(clicker);
        registry.Register(keyLoop);
        registry.Register(hideout);
        registry.Register(settingsTool);
        var host = new ToolHost(registry);
        foreach (var tool in registry.Tools) tool.Initialize(host);

        using var document = JsonDocument.Parse("""
            {
              "target_process": "PathOfExile_x64.exe",
              "auto_detect_poe": false,
              "hotkeys": { "start": "Ctrl+F5", "stop": "F6", "coordinate": "F10" }
            }
            """);
        settingsTool.LoadSettings(document.RootElement);

        Equal("PathOfExile_x64.exe", host.Foreground.TargetProcess!, "目标进程未加载");
        False(host.AutoDetectPoe, "自动检测开关未加载");
        Equal("Ctrl+F5", craft.HotkeyStart, "Craft 启动热键未加载");
        Equal("F10", host.CoordinateHotkey, "坐标热键未加载");

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) settingsTool.SaveSettings(writer);
        var saved = JsonNode.Parse(stream.ToArray())!.AsObject();
        Equal("PathOfExile_x64.exe", saved["target_process"]!.GetValue<string>(), "目标进程未保存");
        Equal(false, saved["auto_detect_poe"]!.GetValue<bool>(), "自动检测开关未保存");
        Equal("Ctrl+F5", saved["hotkeys"]!["start"]!.GetValue<string>(), "启动热键未保存");
        Equal("F10", saved["hotkeys"]!["coordinate"]!.GetValue<string>(), "坐标热键未保存");

        foreach (var tool in registry.Tools) tool.OnShutdown();
    });
}

static void GradientSpeedSettingsRoundTrip()
{
    RunInSta(() =>
    {
        var fixture = CreateSettingsFixture();
        var host = fixture.Host;
        var settings = fixture.Settings;
        True(host.Storage.DataDir.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase) &&
             AppContext.BaseDirectory.Contains("内部用例", StringComparison.Ordinal), "速度验证必须使用隔离目录");
        var path = Path.Combine(host.Storage.DataDir, "settings.json");
        var original = File.Exists(path) ? File.ReadAllBytes(path) : null;
        try
        {
            foreach (var json in new[] { "{}", "{\"gradient_speed\":-1}", "{\"gradient_speed\":6}",
                "{\"gradient_speed\":3.5}", "{\"gradient_speed\":true}", "{\"gradient_speed\":\"5\"}" })
            {
                using var invalid = JsonDocument.Parse(json);
                settings.LoadSettings(invalid.RootElement);
                Equal(SettingsDefaults.GradientSpeed, host.GradientSpeed, "缺失或非法速度应兼容默认值");
            }
            host.Storage.SaveSettings(JsonNode.Parse("""
                {"host":{"auto_detect_poe":false,"host_marker":"保留"},
                 "craft":{"delay_ms":77},"other_marker":"保留"}
                """)!.AsObject());
            foreach (var speed in new[] { 0, 5, 1 })
            {
                host.SaveGradientSpeed(speed);
                var stored = host.Storage.LoadSettings();
                Equal(speed, stored["host"]!["gradient_speed"]!.GetValue<int>(), "改动速度必须立即落盘，包括 0");
                Equal("保留", stored["host"]!["host_marker"]!.GetValue<string>(), "速度单项保存不能覆盖宿主其他字段");
                Equal(77, stored["craft"]!["delay_ms"]!.GetValue<int>(), "速度不能改变洗词缀设置");
                Equal("保留", stored["other_marker"]!.GetValue<string>(), "速度不能覆盖其他配置");
                host.GradientSpeed = SettingsDefaults.GradientSpeed;
                settings.LoadSettings(JsonSerializer.SerializeToElement(stored["host"]));
                Equal(speed, host.GradientSpeed, "重新加载必须恢复速度，不能重置成 2");
                ToolSettingsPersistence.SaveSections(host.Storage, [settings]);
                var savedHost = host.Storage.LoadSettings()["host"]!.AsObject();
                Equal(speed, savedHost["gradient_speed"]!.GetValue<int>(), "设置页/退出整节保存不能丢失速度");
                True(savedHost.Select(field => field.Key).SequenceEqual(new[]
                    { "target_process", "auto_detect_poe", "gradient_speed", "hotkeys", "admin_prompt_shown", "admin_launch_enabled" }),
                    "旧淡彩配置整节保存保持原有字段及顺序");
                // 恢复标记，继续检查下一次单项写入不会覆盖同节其他字段。
                host.Storage.UpdateSettings(root => root["host"]!["host_marker"] = "保留");
            }
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                ExpectStorageFailure(() => host.SaveGradientSpeed(4), StorageFailureKind.FileAccess, path);
                Equal(1, host.GradientSpeed, "写入失败不能改变内存中的已保存速度");
            }
            Equal(1, host.Storage.LoadSettings()["host"]!["gradient_speed"]!.GetValue<int>(), "失败后原文件速度必须保持");
        }
        finally
        {
            foreach (var tool in host.RegisteredTools) tool.OnShutdown();
            host.Hotkeys.UnregisterAll(); host.Sound.Dispose(); host.Notification.Dispose(); host.Network.Dispose();
            if (original is null) File.Delete(path); else File.WriteAllBytes(path, original);
        }
    });
}

static void ToolHostBuildsEnabledHotkeySet()
{
    RunInSta(() =>
    {
        var craft = new CraftTool();
        var clicker = new ClickerTool();
        var keyLoop = new KeyLoopTool();
        var hideout = new HideoutTool();
        var settingsTool = new SettingsTool(craft, clicker, keyLoop, hideout);
        var registry = new ToolRegistry();
        registry.Register(craft);
        registry.Register(clicker);
        registry.Register(keyLoop);
        registry.Register(hideout);
        registry.Register(settingsTool);
        var host = new ToolHost(registry);
        foreach (var tool in registry.Tools) tool.Initialize(host);

        var requests = host.BuildHotkeyRequests();
        Equal(3, requests.Count, "默认仅启用 Craft，应注册启动、停止和坐标三个热键");

        clicker.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
        keyLoop.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
        hideout.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true }));
        requests = host.BuildHotkeyRequests();
        Equal(7, requests.Count, "应汇总 Craft 2 + Clicker 2 + KeyLoop 1 + Hideout 1 + 坐标 1");
        Equal(1, requests.Count(request => request.DisplayName == "坐标录制"), "坐标热键必须只注册一次");

        foreach (var tool in registry.Tools) tool.OnShutdown();
    });
}

static void ToolHostSkipsUnassignedHotkeys()
{
    RunInSta(() =>
    {
        var fixture = CreateSettingsFixture();
        fixture.Settings.LoadSettings(JsonSerializer.SerializeToElement(new
        {
            hotkeys = new { start = "", stop = "", coordinate = "" },
        }));
        fixture.Clicker.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true, hotkey = "", hold_hotkey = "" }));
        fixture.KeyLoop.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true, hotkey = "" }));
        fixture.Hideout.LoadSettings(JsonSerializer.SerializeToElement(new { enabled = true, hotkey = "" }));
        Equal(0, fixture.Host.BuildHotkeyRequests().Count, "已启用工具的空热键也必须被过滤");

        fixture.Host.CoordinateHotkey = "F12";
        var request = fixture.Host.BuildHotkeyRequests().Single();
        Equal("坐标录制", request.DisplayName, "非空宿主热键不得被空工具热键过滤");
        Equal("F12", request.Key, "必须保留当前有效绑定");
    });
}

static (SettingsTool Settings, CraftTool Craft, ClickerTool Clicker, KeyLoopTool KeyLoop,
    HideoutTool Hideout, ToolHost Host) CreateSettingsFixture()
{
    var craft = new CraftTool();
    var clicker = new ClickerTool();
    var keyLoop = new KeyLoopTool();
    var hideout = new HideoutTool();
    var settings = new SettingsTool(craft, clicker, keyLoop, hideout);
    var registry = new ToolRegistry();
    foreach (var tool in new ITool[] { craft, clicker, keyLoop, hideout, settings }) registry.Register(tool);
    var host = new ToolHost(registry);
    settings.Initialize(host);
    // 不初始化各工具引擎，避免测试启动后台任务、读取用户规则或发送输入。
    return (settings, craft, clicker, keyLoop, hideout, host);
}

static JsonElement SerializeToolSettings(ITool tool)
{
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream)) tool.SaveSettings(writer);
    using var document = JsonDocument.Parse(stream.ToArray());
    return document.RootElement.Clone();
}

static void SoundFilesStayInsideSoundDirectory()
{
    WithTempDirectory(directory =>
    {
        File.WriteAllBytes(Path.Combine(directory, "default_ding.mp3"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(directory, "custom.ogg"), [1, 2, 3]);
        File.WriteAllText(Path.Combine(directory, "ignore.txt"), "not audio");
        var sound = new SoundService(directory);

        var files = sound.ScanSounds();
        Equal(2, files.Count, "只应扫描声明的音频扩展名");
        True(files.Contains("default_ding.mp3"), "默认 mp3 未被扫描");
        True(files.Contains("custom.ogg"), "自定义 ogg 未被扫描");

        True(sound.TryResolveSoundFile("default_ding.wav", out var resolved, out _),
            "旧默认 wav 名称应按 stem 回退到随包 mp3");
        Equal("default_ding.mp3", Path.GetFileName(resolved), "默认音效回退文件错误");
        False(sound.TryResolveSoundFile("..\\outside.mp3", out _, out _),
            "音效路径穿越必须被拒绝");
        False(sound.TryResolveSoundFile("unsupported.aac", out _, out _),
            "未声明扩展名必须被拒绝");
    });
}

static void NetworkVersionComparisonIsNumeric()
{
    True(NetworkService.NeedsUpdate("1.0.10", new Version(1, 0, 9)),
        "1.0.10 必须大于 1.0.9");
    False(NetworkService.NeedsUpdate("1.0.9", new Version(1, 0, 10)),
        "旧版本不得触发更新");
    False(NetworkService.NeedsUpdate("invalid", new Version(1, 0, 10)),
        "非法版本文本不得触发强制更新");
}

static void PingPayloadContainsOnlyFixedFields()
{
    var root = NetworkService.CreatePingPayload();
    Equal("event", root["type"]!.GetValue<string>(), "统计载荷类型错误");
    var payload = root["payload"]!.AsObject();
    var expected = new[] { "website", "url", "hostname", "language", "screen", "title", "event" };
    Equal(expected.Length, payload.Count, "匿名载荷字段数量发生变化，必须重新审查隐私文案");
    True(expected.All(payload.ContainsKey), "匿名载荷缺少既定固定字段");
    False(payload.ContainsKey("machine"), "不得上传机器名");
    False(payload.ContainsKey("clipboard"), "不得上传剪贴板");
    False(payload.ContainsKey("rules"), "不得上传词缀规则");
}

static void BrowserLinksRequireWebAddresses()
{
    foreach (var url in new[] { "https://example.com/download", "http://example.com/path?a=1", " https://example.com " })
        True(BrowserLauncher.TryNormalize(url, out _), "普通网页地址必须支持");
    foreach (var url in new[] { "", "file:///C:/Windows/notepad.exe", "javascript:alert(1)", "example.com", "https://user:secret@example.com", "https://example.com\n" })
        False(BrowserLauncher.TryNormalize(url, out _), "无效或非网页地址必须被拒绝");
}

static void NetworkValidatesVersionData()
{
    foreach (var body in new[] { "[]", "{\"latest\":42}", "{\"latest\":\"bad\"}", "{\"latest\":\"99.0\",\"url\":null}", "{\"latest\":\"99.0\",\"url\":\"file:///C:/x.exe\"}" })
    {
        var logs = new List<string>();
        using var service = new NetworkService(new StubHttpMessageHandler((_, _) => Task.FromResult(JsonReply(body))), logs.Add);
        True(service.CheckVersionAsync().GetAwaiter().GetResult() is null, "无效新版信息不能触发强制退出");
        Equal(1, logs.Count, "无效信息必须有可诊断日志");
    }
    using var valid = new NetworkService(new StubHttpMessageHandler((_, _) => Task.FromResult(JsonReply("{\"latest\":\"99.0\",\"url\":\"https://example.com/new\"}"))), _ => { });
    var result = valid.CheckVersionAsync().GetAwaiter().GetResult();
    True(result is not null, "有效新版必须保持更新能力");
    Equal("https://example.com/new", result!.DownloadUrl, "下载地址错误");
}

static void NetworkKeepsValidAds()
{
    var logs = new List<string>();
    const string body = "{\"ads\":[null,{\"location\":\"top\",\"type\":\"text\",\"text\":\"保留\",\"link\":\"file:///C:/x.exe\"},{\"location\":\"bottom\",\"type\":\"text\",\"text\":\"正常\",\"link\":\"https://example.com/\"},{\"location\":\"top\",\"type\":42,\"text\":\"忽略\"}]}";
    using var service = new NetworkService(new StubHttpMessageHandler((_, _) => Task.FromResult(JsonReply(body))), logs.Add);
    var ads = service.FetchAdsAsync().GetAwaiter().GetResult();
    Equal(2, ads.Count, "坏条目不能丢掉全部广告");
    Equal("保留", ads[0].Text, "无效链接不能删除有效文案");
    True(ads[0].Link is null, "非网页链接不得进入界面");
    Equal("https://example.com/", ads[1].Link!, "正常链接须保留");
    Equal(1, logs.Count, "无效部分汇总记录一次");
}

static void NetworkFailuresAreDiagnosable()
{
    var logs = new List<string>();
    using (var failed = new NetworkService(new StubHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable))), logs.Add))
        True(failed.CheckVersionAsync().GetAwaiter().GetResult() is null, "HTTP 失败应保留静默跳过");
    True(logs.Any(line => line.Contains("HttpRequestException", StringComparison.Ordinal)), "HTTP 失败缺少日志");
    logs.Clear();
    using var oversized = new NetworkService(new StubHttpMessageHandler((_, _) => Task.FromResult(JsonReply(new string(' ', NetworkService.MaxResponseBytes + 1)))), logs.Add);
    Equal(0, oversized.FetchAdsAsync().GetAwaiter().GetResult().Count, "过大响应应使用缺省广告");
    True(logs.Any(line => line.Contains("超过 1MB", StringComparison.Ordinal)), "响应大小保护未留下原因");
}

static void NetworkCancellationIsRespected()
{
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var logs = new List<string>();
    using var cancellation = new CancellationTokenSource();
    using var service = new NetworkService(new StubHttpMessageHandler(async (_, token) =>
    {
        entered.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        return JsonReply("{}");
    }), logs.Add);
    var pending = service.CheckVersionAsync(cancellation.Token);
    True(entered.Task.Wait(TimeSpan.FromSeconds(1)), "虚拟请求未开始");
    cancellation.Cancel();
    Throws<OperationCanceledException>(() => pending.GetAwaiter().GetResult(), "退出取消应传播到请求调用方");
    Throws<OperationCanceledException>(() => service.SendPingAsync(cancellation.Token).GetAwaiter().GetResult(), "取消后不能继续统计请求");
    Throws<OperationCanceledException>(() => service.FetchAdsAsync(cancellation.Token).GetAwaiter().GetResult(), "取消后不能继续广告请求");
    Equal(0, logs.Count, "正常退出取消不应记录为联网故障");
}

static void NetworkPingUsesFixedPayload()
{
    string? body = null;
    string? agent = null;
    using var service = new NetworkService(new StubHttpMessageHandler(async (request, token) =>
    {
        Equal(HttpMethod.Post, request.Method, "统计必须保持 POST");
        Equal("/api/send", request.RequestUri!.AbsolutePath, "统计端点错误");
        body = await request.Content!.ReadAsStringAsync(token);
        agent = request.Headers.UserAgent.ToString();
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
    }), _ => { });
    service.SendPingAsync().GetAwaiter().GetResult();
    True(JsonNode.DeepEquals(NetworkService.CreatePingPayload(), JsonNode.Parse(body!)), "请求不能增加机器或游戏数据");
    True(agent!.Contains(NetworkService.CurrentVersion.ToString(3), StringComparison.Ordinal), "请求头版本必须来自当前程序集");
}

static HttpResponseMessage JsonReply(string body) => new(System.Net.HttpStatusCode.OK)
{
    Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
};

static void PublishProfileKeepsSafeWpfOptions()
{
    var root = FindProjectRoot();
    var profile = XDocument.Load(Path.Combine(root, "Properties", "PublishProfiles", "FrameworkDependent.pubxml"));
    var properties = profile.Descendants("PropertyGroup").Elements()
        .ToDictionary(element => element.Name.LocalName, element => element.Value, StringComparer.OrdinalIgnoreCase);
    Equal("win-x64", properties["RuntimeIdentifier"], "发布目标必须固定为 win-x64");
    Equal("false", properties["SelfContained"].ToLowerInvariant(), "本配置必须保持依赖框架发布");
    Equal("true", properties["PublishSingleFile"].ToLowerInvariant(), "必须启用单文件主程序");
    Equal("false", properties["PublishTrimmed"].ToLowerInvariant(), "WPF 发布不得启用裁剪");

    var projectText = File.ReadAllText(Path.Combine(root, "拾刻.csproj"));
    True(projectText.Contains("sounds\\**", StringComparison.Ordinal), "发布项目必须保留 sounds 资源规则");
    True(projectText.Contains("data\\presets\\**", StringComparison.Ordinal), "发布项目必须保留内置预设资源规则");
}

static void AssemblyVersionIsCurrent()
{
    var project = System.Xml.Linq.XDocument.Load(Path.Combine(FindProjectRoot(), "拾刻.csproj"));
    var expected = Version.Parse(project.Descendants("Version").Single().Value);
    var version = NetworkService.CurrentVersion;
    Equal(expected.Major, version.Major, "程序集 Major 必须与项目声明一致");
    Equal(expected.Minor, version.Minor, "程序集 Minor 必须与项目声明一致");
    Equal(expected.Build, version.Build, "程序集 Build 必须与项目声明一致");
}

static void CraftEngineCanShutdownWhileIdle()
{
    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            var host = new ToolHost(new ToolRegistry());
            var engine = new CraftEngine(host);
            True(engine.Shutdown(TimeSpan.FromSeconds(1)), "空闲常驻任务必须在限定时间内退出");
        }
        catch (Exception ex)
        {
            failure = ex;
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    True(thread.Join(TimeSpan.FromSeconds(2)), "STA 测试线程未在限定时间退出");
    if (failure is not null) throw failure;
}

static void ClickerEngineLifecycleIsSafe()
{
    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            var host = new ToolHost(new ToolRegistry());
            var foreground = false;
            var simulatedClicks = 0;
            var releaseCalls = 0;
            var engine = new ClickerEngine(
                host,
                () => foreground,
                (_, _) =>
                {
                    Interlocked.Increment(ref simulatedClicks);
                    return Task.CompletedTask;
                },
                () => Interlocked.Increment(ref releaseCalls));

            True(engine.Start(ClickerMouseButton.Left, 10), "Clicker 首次启动应成功");
            Thread.Sleep(60);
            Equal(0, simulatedClicks, "非目标前台时不得调用模拟点击动作");

            foreground = true;
            True(SpinWait.SpinUntil(() => engine.ClickCount >= 3, TimeSpan.FromSeconds(1)),
                "回到目标前台后 Clicker 应恢复运行");
            True(engine.Stop(), "运行中的 Clicker 应可停止");
            Thread.Sleep(80);
            var stoppedCount = engine.ClickCount;
            Equal(1, releaseCalls, "Clicker 停止后应执行一次鼠标释放兜底");
            Thread.Sleep(60);
            Equal(stoppedCount, engine.ClickCount, "停止后点击计数不得继续增长");
            Equal(stoppedCount, simulatedClicks, "引擎计数必须与成功模拟点击次数一致");

            True(engine.Start(ClickerMouseButton.Right, 15), "同一常驻任务停止后应能再次启动");
            True(SpinWait.SpinUntil(() => engine.ClickCount >= 2, TimeSpan.FromSeconds(1)),
                "Clicker 第二次运行应正常计数");
            True(engine.Stop(), "Clicker 第二次运行应可停止");
            Thread.Sleep(60);
            True(engine.Shutdown(TimeSpan.FromSeconds(1)), "Clicker 常驻任务必须在限定时间内关闭");
        }
        catch (Exception ex)
        {
            failure = ex;
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    True(thread.Join(TimeSpan.FromSeconds(3)), "Clicker STA 测试线程未在限定时间退出");
    if (failure is not null) throw failure;
}

static void KeyLoopEngineLifecycleIsSafe()
{
    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            var host = new ToolHost(new ToolRegistry());
            var foreground = false;
            var simulated = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var simulatedGate = new object();
            var engine = new KeyLoopEngine(
                host,
                () => foreground,
                (key, _) =>
                {
                    lock (simulatedGate)
                        simulated[key] = simulated.GetValueOrDefault(key) + 1;
                    return Task.CompletedTask;
                });
            var slots = new[]
            {
                new KeyLoopSlot { Enabled = true, Key = "q", DelaySeconds = 0.1 },
                new KeyLoopSlot { Enabled = true, Key = "w", DelaySeconds = 0.2 },
            };

            True(engine.Start(slots), "KeyLoop 合法配置应启动");
            Thread.Sleep(60);
            Equal(0, engine.PressCounts.Sum(), "非目标前台时不得调用模拟按键动作");

            foreground = true;
            True(SpinWait.SpinUntil(() =>
            {
                var counts = engine.PressCounts;
                return counts[0] >= 3 && counts[1] >= 2;
            }, TimeSpan.FromSeconds(2)), "两个槽位应按独立间隔运行");
            True(engine.Stop(), "运行中的 KeyLoop 应可停止");
            Thread.Sleep(150);
            var stoppedCounts = engine.PressCounts.ToArray();
            Thread.Sleep(150);
            True(stoppedCounts.SequenceEqual(engine.PressCounts), "停止后各槽位计数不得继续增长");
            lock (simulatedGate)
            {
                Equal(stoppedCounts[0], simulated.GetValueOrDefault("q"), "q 槽位计数应对应模拟按键次数");
                Equal(stoppedCounts[1], simulated.GetValueOrDefault("w"), "w 槽位计数应对应模拟按键次数");
            }
            True(engine.Shutdown(TimeSpan.FromSeconds(1)), "KeyLoop 的 10 个常驻任务必须在限定时间内关闭");
        }
        catch (Exception ex)
        {
            failure = ex;
        }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    True(thread.Join(TimeSpan.FromSeconds(5)), "KeyLoop STA 测试线程未在限定时间退出");
    if (failure is not null) throw failure;
}

static void CraftRulesSnapshotIsIndependent()
{
    var source = new CraftRules
    {
        Mode = CraftMode.AltAugRegal,
        PrimaryHitCount = 2,
        SecondaryHitCount = 1,
    };
    source.PrimaryAffixes.Add(new AffixRule { Text = "生命" });
    source.SecondaryAffixes.Add(new AffixRule { Text = "抗性" });

    var snapshot = source.CreateSnapshot();
    source.Mode = CraftMode.Single;
    source.PrimaryHitCount = 0;
    source.PrimaryAffixes.Clear();
    source.SecondaryAffixes.Clear();

    Equal(CraftMode.AltAugRegal, snapshot.Mode, "快照模式不应随源对象改变");
    Equal(2, snapshot.PrimaryHitCount, "快照命中数不应随源对象改变");
    Equal("生命", snapshot.PrimaryAffixes.Single().Text, "快照主词缀应深拷贝");
    Equal("抗性", snapshot.SecondaryAffixes.Single().Text, "快照次词缀应深拷贝");
}

static CraftRules Rules(string primary)
{
    var rules = new CraftRules { PrimaryHitCount = 1 };
    rules.PrimaryAffixes.Add(new AffixRule { Text = primary });
    return rules;
}

static string MagicItemWithOneAffix() => """
    物品类别: 单手剑
    稀 有 度: 魔法
    霜语
    皇家短剑
    --------
    { 固定基底词缀 — 武器 }
    增加 20% 全域伤害
    --------
    { 前缀属性 "急冻的" (等阶：6) — 伤害, 元素, 冰霜, 攻击 }
    该装备附加 52 - 81 基础冰霜伤害
    (吸取的魔力会随时间逐渐回复)
    （中文说明不属于词缀）
    --------
    物品等级: 84
    需求:
    等级: 60
    """;

static void Equal<T>(T expected, T actual, string message) where T : notnull
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"{message}；expected={expected}, actual={actual}");
}

static void False(bool value, string message)
{
    if (value) throw new InvalidOperationException(message);
}

static void True(bool value, string message)
{
    if (!value) throw new InvalidOperationException(message);
}

static void Throws<TException>(Action action, string message) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException(message);
}

static void ExpectStorageFailure(Action action, StorageFailureKind kind, string path)
{
    try { action(); }
    catch (StorageException error)
    {
        Equal(kind, error.Kind, "存储异常分类错误");
        Equal(path, error.FilePath, "存储异常应保留实际路径");
        True(error.InnerException is not null, "必须保留原始错误供诊断");
        return;
    }
    throw new InvalidOperationException("预期存储失败，但操作成功");
}

static void WithTempDirectory(Action<string> action)
{
    var baseDirectory = Path.Combine(Path.GetTempPath(), "ShiKe.InternalTests");
    var directory = Path.Combine(baseDirectory, Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    try
    {
        action(directory);
    }
    finally
    {
        var fullDirectory = Path.GetFullPath(directory);
        var fullBase = Path.GetFullPath(baseDirectory) + Path.DirectorySeparatorChar;
        if (!fullDirectory.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("拒绝清理测试根目录之外的路径");
        if (Directory.Exists(fullDirectory)) Directory.Delete(fullDirectory, recursive: true);
    }
}

static void RunInSta(Action action)
{
    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try { action(); }
        catch (Exception ex) { failure = ex; }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    True(thread.Join(TimeSpan.FromSeconds(5)), "STA 测试线程未在限定时间退出");
    if (failure is not null) throw failure;
}

static string FindProjectRoot()
{
    DirectoryInfo? directory = new(AppContext.BaseDirectory);
    while (directory is not null)
    {
        if (File.Exists(Path.Combine(directory.FullName, "拾刻.csproj")))
            return directory.FullName;
        var sourceDirectory = Path.Combine(directory.FullName, "源码");
        if (File.Exists(Path.Combine(sourceDirectory, "拾刻.csproj")))
            return sourceDirectory;
        directory = directory.Parent;
    }
    throw new InvalidOperationException("无法定位拾刻.csproj");
}

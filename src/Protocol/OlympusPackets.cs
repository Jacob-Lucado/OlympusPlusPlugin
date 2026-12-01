// Generated from protocol/olympus-packets.json by protocol/generate.py. Do not edit by hand.

namespace OlympusPlus.Protocol;

/// <summary>Packets the client sends. Each name is the client composer without its suffix.</summary>
public static class Incoming
{
    /// <summary>RoomUnitBackgroundComposer (Arcturus 1031).</summary>
    public const uint RoomUnitBackground = 12000;
    /// <summary>MakeMultipleOffersMessageComposer (Arcturus 1551).</summary>
    public const uint MakeMultipleOffers = 12001;
    /// <summary>BuildersClubQueryFurniCountMessageComposer (Arcturus 2529).</summary>
    public const uint BuildersClubQueryFurniCount = 12002;
    /// <summary>SendChatGifComposer (Arcturus 4090).</summary>
    public const uint SendChatGif = 12003;
    /// <summary>SaveVoiceMessageComposer (Arcturus 4091).</summary>
    public const uint SaveVoice = 12004;
    /// <summary>RequestMentionsComposer (Arcturus 4803).</summary>
    public const uint RequestMentions = 12005;
    /// <summary>MarkMentionsReadComposer (Arcturus 4804).</summary>
    public const uint MarkMentionsRead = 12006;
    /// <summary>DeleteMentionComposer (Arcturus 4805).</summary>
    public const uint DeleteMention = 12007;
    /// <summary>RequestBattlePassComposer (Arcturus 4820).</summary>
    public const uint RequestBattlePass = 12008;
    /// <summary>ClaimBattlePassTierComposer (Arcturus 4821).</summary>
    public const uint ClaimBattlePassTier = 12009;
    /// <summary>RequestBattlePassAdminComposer (Arcturus 4823).</summary>
    public const uint RequestBattlePassAdmin = 12010;
    /// <summary>SaveBattlePassSeasonComposer (Arcturus 4824).</summary>
    public const uint SaveBattlePassSeason = 12011;
    /// <summary>SaveBattlePassTiersComposer (Arcturus 4825).</summary>
    public const uint SaveBattlePassTiers = 12012;
    /// <summary>SaveBattlePassTasksComposer (Arcturus 4826).</summary>
    public const uint SaveBattlePassTasks = 12013;
    /// <summary>BuildersToolStyleComposer (Arcturus 4831).</summary>
    public const uint BuildersToolStyle = 12014;
    /// <summary>BuildersToolWalkTileComposer (Arcturus 4832).</summary>
    public const uint BuildersToolWalkTile = 12015;
    /// <summary>BuildersToolRoomStyleComposer (Arcturus 4833).</summary>
    public const uint BuildersToolRoomStyle = 12016;
    /// <summary>BuildersToolRoomWalkTileComposer (Arcturus 4834).</summary>
    public const uint BuildersToolRoomWalkTile = 12017;
    /// <summary>SetRoomSurfaceStyleComposer (Arcturus 4836).</summary>
    public const uint SetRoomSurfaceStyle = 12018;
    /// <summary>SetRoomAmbientComposer (Arcturus 4838).</summary>
    public const uint SetRoomAmbient = 12019;
    /// <summary>GetGramFeedComposer (Arcturus 4850).</summary>
    public const uint GetGramFeed = 12020;
    /// <summary>GramLikeComposer (Arcturus 4852).</summary>
    public const uint GramLike = 12021;
    /// <summary>GetGramCommentsComposer (Arcturus 4854).</summary>
    public const uint GetGramComments = 12022;
    /// <summary>GramCommentComposer (Arcturus 4856).</summary>
    public const uint GramComment = 12023;
    /// <summary>GramDeleteCommentComposer (Arcturus 4857).</summary>
    public const uint GramDeleteComment = 12024;
    /// <summary>GetGramPhotosComposer (Arcturus 4858).</summary>
    public const uint GetGramPhotos = 12025;
    /// <summary>GramPublishPhotoComposer (Arcturus 4860).</summary>
    public const uint GramPublishPhoto = 12026;
    /// <summary>GramPublishTextComposer (Arcturus 4861).</summary>
    public const uint GramPublishText = 12027;
    /// <summary>GetGramProfileComposer (Arcturus 4863).</summary>
    public const uint GetGramProfile = 12028;
    /// <summary>GramFollowComposer (Arcturus 4865).</summary>
    public const uint GramFollow = 12029;
    /// <summary>DeleteMessengerMessageComposer (Arcturus 4904).</summary>
    public const uint DeleteMessenger = 12030;
    /// <summary>ClearMessengerConversationComposer (Arcturus 4905).</summary>
    public const uint ClearMessengerConversation = 12031;
    /// <summary>RequestFriendRoomsComposer (Arcturus 4910).</summary>
    public const uint RequestFriendRooms = 12032;
    /// <summary>RequestPrefixesComposer (Arcturus 7011).</summary>
    public const uint RequestPrefixes = 12033;
    /// <summary>SetActivePrefixComposer (Arcturus 7012).</summary>
    public const uint SetActivePrefix = 12034;
    /// <summary>DeletePrefixComposer (Arcturus 7013).</summary>
    public const uint DeletePrefix = 12035;
    /// <summary>PurchasePrefixComposer (Arcturus 7014).</summary>
    public const uint PurchasePrefix = 12036;
    /// <summary>RequestNickIconsComposer (Arcturus 7015).</summary>
    public const uint RequestNickIcons = 12037;
    /// <summary>PurchaseNickIconComposer (Arcturus 7016).</summary>
    public const uint PurchaseNickIcon = 12038;
    /// <summary>SetActiveNickIconComposer (Arcturus 7017).</summary>
    public const uint SetActiveNickIcon = 12039;
    /// <summary>PurchaseCatalogPrefixComposer (Arcturus 7018).</summary>
    public const uint PurchaseCatalogPrefix = 12040;
    /// <summary>SetDisplayOrderComposer (Arcturus 7019).</summary>
    public const uint SetDisplayOrder = 12041;
    /// <summary>YouTubeRoomPlayComposer (Arcturus 8001).</summary>
    public const uint YouTubeRoomPlay = 12042;
    /// <summary>YouTubeRoomWatchingComposer (Arcturus 8002).</summary>
    public const uint YouTubeRoomWatching = 12043;
    /// <summary>YouTubeRoomSettingsComposer (Arcturus 8003).</summary>
    public const uint YouTubeRoomSettings = 12044;
    /// <summary>HousekeepingFindUserByNameComposer (Arcturus 9100).</summary>
    public const uint HousekeepingFindUserByName = 12045;
    /// <summary>HousekeepingFindUserByIdComposer (Arcturus 9101).</summary>
    public const uint HousekeepingFindUserById = 12046;
    /// <summary>HousekeepingBanUserComposer (Arcturus 9102).</summary>
    public const uint HousekeepingBanUser = 12047;
    /// <summary>HousekeepingUnbanUserComposer (Arcturus 9103).</summary>
    public const uint HousekeepingUnbanUser = 12048;
    /// <summary>HousekeepingMuteUserComposer (Arcturus 9104).</summary>
    public const uint HousekeepingMuteUser = 12049;
    /// <summary>HousekeepingKickUserComposer (Arcturus 9105).</summary>
    public const uint HousekeepingKickUser = 12050;
    /// <summary>HousekeepingForceDisconnectUserComposer (Arcturus 9106).</summary>
    public const uint HousekeepingForceDisconnectUser = 12051;
    /// <summary>HousekeepingSetUserRankComposer (Arcturus 9107).</summary>
    public const uint HousekeepingSetUserRank = 12052;
    /// <summary>HousekeepingTradeLockUserComposer (Arcturus 9108).</summary>
    public const uint HousekeepingTradeLockUser = 12053;
    /// <summary>HousekeepingResetUserPasswordComposer (Arcturus 9109).</summary>
    public const uint HousekeepingResetUserPassword = 12054;
    /// <summary>HousekeepingFindRoomByIdComposer (Arcturus 9110).</summary>
    public const uint HousekeepingFindRoomById = 12055;
    /// <summary>HousekeepingSearchRoomsComposer (Arcturus 9111).</summary>
    public const uint HousekeepingSearchRooms = 12056;
    /// <summary>HousekeepingRoomStateComposer (Arcturus 9112).</summary>
    public const uint HousekeepingRoomState = 12057;
    /// <summary>HousekeepingMuteRoomComposer (Arcturus 9113).</summary>
    public const uint HousekeepingMuteRoom = 12058;
    /// <summary>HousekeepingKickAllFromRoomComposer (Arcturus 9114).</summary>
    public const uint HousekeepingKickAllFromRoom = 12059;
    /// <summary>HousekeepingTransferRoomOwnershipComposer (Arcturus 9115).</summary>
    public const uint HousekeepingTransferRoomOwnership = 12060;
    /// <summary>HousekeepingDeleteRoomComposer (Arcturus 9116).</summary>
    public const uint HousekeepingDeleteRoom = 12061;
    /// <summary>HousekeepingGiveCreditsComposer (Arcturus 9117).</summary>
    public const uint HousekeepingGiveCredits = 12062;
    /// <summary>HousekeepingGiveCurrencyComposer (Arcturus 9118).</summary>
    public const uint HousekeepingGiveCurrency = 12063;
    /// <summary>HousekeepingGrantItemComposer (Arcturus 9119).</summary>
    public const uint HousekeepingGrantItem = 12064;
    /// <summary>HousekeepingSetHcSubscriptionComposer (Arcturus 9120).</summary>
    public const uint HousekeepingSetHcSubscription = 12065;
    /// <summary>HousekeepingSendHotelAlertComposer (Arcturus 9121).</summary>
    public const uint HousekeepingSendHotelAlert = 12066;
    /// <summary>HousekeepingGetDashboardComposer (Arcturus 9122).</summary>
    public const uint HousekeepingGetDashboard = 12067;
    /// <summary>HousekeepingListActionLogComposer (Arcturus 9123).</summary>
    public const uint HousekeepingListActionLog = 12068;
    /// <summary>RequestRareValuesComposer (Arcturus 9300).</summary>
    public const uint RequestRareValues = 12069;
    /// <summary>WheelOpenComposer (Arcturus 9301).</summary>
    public const uint WheelOpen = 12070;
    /// <summary>WheelSpinComposer (Arcturus 9302).</summary>
    public const uint WheelSpin = 12071;
    /// <summary>WheelBuySpinComposer (Arcturus 9303).</summary>
    public const uint WheelBuySpin = 12072;
    /// <summary>WheelAdminGetPrizesComposer (Arcturus 9304).</summary>
    public const uint WheelAdminGetPrizes = 12073;
    /// <summary>WheelAdminSavePrizesComposer (Arcturus 9305).</summary>
    public const uint WheelAdminSavePrizes = 12074;
    /// <summary>SoundboardPlayComposer (Arcturus 9306).</summary>
    public const uint SoundboardPlay = 12075;
    /// <summary>SoundboardSetEnabledComposer (Arcturus 9307).</summary>
    public const uint SoundboardSetEnabled = 12076;
    /// <summary>SoundboardRequestSettingsComposer (Arcturus 9340).</summary>
    public const uint SoundboardRequestSettings = 12077;
    /// <summary>SoundboardSaveVolumeComposer (Arcturus 9341).</summary>
    public const uint SoundboardSaveVolume = 12078;
    /// <summary>SoundboardCatalogRequestComposer (Arcturus 9342).</summary>
    public const uint SoundboardCatalogRequest = 12079;
    /// <summary>SoundboardCatalogUpsertComposer (Arcturus 9343).</summary>
    public const uint SoundboardCatalogUpsert = 12080;
    /// <summary>SoundboardCatalogReorderComposer (Arcturus 9344).</summary>
    public const uint SoundboardCatalogReorder = 12081;
    /// <summary>GetBadgeLeaderboardComposer (Arcturus 9370).</summary>
    public const uint GetBadgeLeaderboard = 12082;
    /// <summary>BadgeAdminRequestComposer (Arcturus 9380).</summary>
    public const uint BadgeAdminRequest = 12083;
    /// <summary>BadgeAdminSetRarityComposer (Arcturus 9381).</summary>
    public const uint BadgeAdminSetRarity = 12084;
    /// <summary>BadgeAdminUploadComposer (Arcturus 9382).</summary>
    public const uint BadgeAdminUpload = 12085;
    /// <summary>HotelViewLandingRequestComposer (Arcturus 9410).</summary>
    public const uint HotelViewLandingRequest = 12086;
    /// <summary>HotelViewLandingSaveComposer (Arcturus 9411).</summary>
    public const uint HotelViewLandingSave = 12087;
    /// <summary>HotelViewLandingSaveSceneComposer (Arcturus 9412).</summary>
    public const uint HotelViewLandingSaveScene = 12088;
    /// <summary>HotelViewLandingVoteComposer (Arcturus 9413).</summary>
    public const uint HotelViewLandingVote = 12089;
    /// <summary>HotelViewLandingResetVotesComposer (Arcturus 9414).</summary>
    public const uint HotelViewLandingResetVotes = 12090;
    /// <summary>UseHabbiconComposer (Arcturus 9417).</summary>
    public const uint UseHabbicon = 12091;
    /// <summary>ReceptionImagesRequestComposer (Arcturus 9418).</summary>
    public const uint ReceptionImagesRequest = 12092;
    /// <summary>ReceptionImageUploadComposer (Arcturus 9419).</summary>
    public const uint ReceptionImageUpload = 12093;
    /// <summary>CustomBadgesRequestComposer (Arcturus 9450).</summary>
    public const uint CustomBadgesRequest = 12094;
    /// <summary>CustomBadgeSaveComposer (Arcturus 9451).</summary>
    public const uint CustomBadgeSave = 12095;
    /// <summary>CustomBadgeDeleteComposer (Arcturus 9452).</summary>
    public const uint CustomBadgeDelete = 12096;
    /// <summary>CustomBadgeTextsRequestComposer (Arcturus 9453).</summary>
    public const uint CustomBadgeTextsRequest = 12097;
    /// <summary>CreditsResponseComposer (Arcturus 9460).</summary>
    public const uint CreditsResponse = 12098;
    /// <summary>EmuStatsRequestComposer (Arcturus 9470).</summary>
    public const uint EmuStatsRequest = 12099;
    /// <summary>TranslationLanguagesRequestComposer (Arcturus 10032).</summary>
    public const uint TranslationLanguagesRequest = 12100;
    /// <summary>TranslationTextRequestComposer (Arcturus 10033).</summary>
    public const uint TranslationTextRequest = 12101;
    /// <summary>FurniEditorSearchComposer (Arcturus 10040).</summary>
    public const uint FurniEditorSearch = 12102;
    /// <summary>FurniEditorDetailComposer (Arcturus 10041).</summary>
    public const uint FurniEditorDetail = 12103;
    /// <summary>FurniEditorBySpriteComposer (Arcturus 10042).</summary>
    public const uint FurniEditorBySprite = 12104;
    /// <summary>FurniEditorInteractionsComposer (Arcturus 10043).</summary>
    public const uint FurniEditorInteractions = 12105;
    /// <summary>FurniEditorUpdateComposer (Arcturus 10044).</summary>
    public const uint FurniEditorUpdate = 12106;
    /// <summary>FurniEditorDeleteComposer (Arcturus 10045).</summary>
    public const uint FurniEditorDelete = 12107;
    /// <summary>FurniEditorUpdateFurnidataComposer (Arcturus 10046).</summary>
    public const uint FurniEditorUpdateFurnidata = 12108;
    /// <summary>FurniEditorRevertFurnidataComposer (Arcturus 10048).</summary>
    public const uint FurniEditorRevertFurnidata = 12109;
    /// <summary>FurniEditorImportTextComposer (Arcturus 10049).</summary>
    public const uint FurniEditorImportText = 12110;
    /// <summary>CatalogAdminSavePageComposer (Arcturus 10050).</summary>
    public const uint CatalogAdminSavePage = 12111;
    /// <summary>CatalogAdminCreatePageComposer (Arcturus 10051).</summary>
    public const uint CatalogAdminCreatePage = 12112;
    /// <summary>CatalogAdminDeletePageComposer (Arcturus 10052).</summary>
    public const uint CatalogAdminDeletePage = 12113;
    /// <summary>CatalogAdminSaveOfferComposer (Arcturus 10053).</summary>
    public const uint CatalogAdminSaveOffer = 12114;
    /// <summary>CatalogAdminCreateOfferComposer (Arcturus 10054).</summary>
    public const uint CatalogAdminCreateOffer = 12115;
    /// <summary>CatalogAdminDeleteOfferComposer (Arcturus 10055).</summary>
    public const uint CatalogAdminDeleteOffer = 12116;
    /// <summary>CatalogAdminMovePageComposer (Arcturus 10057).</summary>
    public const uint CatalogAdminMovePage = 12117;
    /// <summary>CatalogAdminLoadOfferComposer (Arcturus 10062).</summary>
    public const uint CatalogAdminLoadOffer = 12118;
    /// <summary>CatalogAdminLoadPageComposer (Arcturus 10063).</summary>
    public const uint CatalogAdminLoadPage = 12119;
    /// <summary>CatalogAdminSetPageEnabledComposer (Arcturus 10064).</summary>
    public const uint CatalogAdminSetPageEnabled = 12120;
    /// <summary>CatalogAdminSetPageVisibleComposer (Arcturus 10065).</summary>
    public const uint CatalogAdminSetPageVisible = 12121;
    /// <summary>CatalogAdminReorderOffersComposer (Arcturus 10066).</summary>
    public const uint CatalogAdminReorderOffers = 12122;
    /// <summary>CatalogStudioOpenSessionComposer (Arcturus 10067).</summary>
    public const uint CatalogStudioOpenSession = 12123;
    /// <summary>CatalogStudioHistoryComposer (Arcturus 10071).</summary>
    public const uint CatalogStudioHistory = 12124;
    /// <summary>CatalogStudioUndoComposer (Arcturus 10072).</summary>
    public const uint CatalogStudioUndo = 12125;
    /// <summary>CatalogStudioValidateComposer (Arcturus 10073).</summary>
    public const uint CatalogStudioValidate = 12126;
    /// <summary>CatalogStudioExportComposer (Arcturus 10078).</summary>
    public const uint CatalogStudioExport = 12127;
    /// <summary>CatalogStudioDocumentDryRunComposer (Arcturus 10079).</summary>
    public const uint CatalogStudioDocumentDryRun = 12128;
    /// <summary>CatalogStudioDocumentApplyComposer (Arcturus 10080).</summary>
    public const uint CatalogStudioDocumentApply = 12129;
    /// <summary>DiscordLinkRequestComposer (Arcturus 10300).</summary>
    public const uint DiscordLinkRequest = 12130;
    /// <summary>DiscordUnlinkComposer (Arcturus 10301).</summary>
    public const uint DiscordUnlink = 12131;
    /// <summary>DiscordStatusRequestComposer (Arcturus 10302).</summary>
    public const uint DiscordStatusRequest = 12132;
}

/// <summary>Packets the client reads. Each name is the client event without its suffix.</summary>
public static class Outgoing
{
    /// <summary>MentionReceivedEvent (Arcturus 4801).</summary>
    public const uint MentionReceived = 12500;
    /// <summary>MentionsListEvent (Arcturus 4802).</summary>
    public const uint MentionsList = 12501;
    /// <summary>BattlePassEvent (Arcturus 4822).</summary>
    public const uint BattlePass = 12502;
    /// <summary>BattlePassAdminEvent (Arcturus 4827).</summary>
    public const uint BattlePassAdmin = 12503;
    /// <summary>FurniStyleEvent (Arcturus 4830).</summary>
    public const uint FurniStyle = 12504;
    /// <summary>RoomSurfaceStyleEvent (Arcturus 4835).</summary>
    public const uint RoomSurfaceStyle = 12505;
    /// <summary>RoomAmbientEvent (Arcturus 4837).</summary>
    public const uint RoomAmbient = 12506;
    /// <summary>GramFeedEvent (Arcturus 4851).</summary>
    public const uint GramFeed = 12507;
    /// <summary>GramPostUpdateEvent (Arcturus 4853).</summary>
    public const uint GramPostUpdate = 12508;
    /// <summary>GramCommentsEvent (Arcturus 4855).</summary>
    public const uint GramComments = 12509;
    /// <summary>GramPhotosEvent (Arcturus 4859).</summary>
    public const uint GramPhotos = 12510;
    /// <summary>GramNewPostEvent (Arcturus 4862).</summary>
    public const uint GramNewPost = 12511;
    /// <summary>GramProfileEvent (Arcturus 4864).</summary>
    public const uint GramProfile = 12512;
    /// <summary>MessengerMessageDeletedEvent (Arcturus 4906).</summary>
    public const uint MessengerMessageDeleted = 12513;
    /// <summary>FriendRoomsEvent (Arcturus 4910).</summary>
    public const uint FriendRooms = 12514;
    /// <summary>HanditemBlockStateMessageEvent (Arcturus 5105).</summary>
    public const uint HanditemBlockState = 12515;
    /// <summary>TranslationLanguagesEvent (Arcturus 5106).</summary>
    public const uint TranslationLanguages = 12516;
    /// <summary>TranslationResultEvent (Arcturus 5107).</summary>
    public const uint TranslationResult = 12517;
    /// <summary>DiscordLinkStatusEvent (Arcturus 5300).</summary>
    public const uint DiscordLinkStatus = 12518;
    /// <summary>UserPrefixesEvent (Arcturus 7001).</summary>
    public const uint UserPrefixes = 12519;
    /// <summary>PrefixReceivedEvent (Arcturus 7002).</summary>
    public const uint PrefixReceived = 12520;
    /// <summary>ActivePrefixUpdatedEvent (Arcturus 7003).</summary>
    public const uint ActivePrefixUpdated = 12521;
    /// <summary>UserNickIconsEvent (Arcturus 7004).</summary>
    public const uint UserNickIcons = 12522;
    /// <summary>CustomPrefixPurchaseFailedEvent (Arcturus 7005).</summary>
    public const uint CustomPrefixPurchaseFailed = 12523;
    /// <summary>YouTubeRoomBroadcastEvent (Arcturus 8001).</summary>
    public const uint YouTubeRoomBroadcast = 12524;
    /// <summary>YouTubeRoomWatchersEvent (Arcturus 8002).</summary>
    public const uint YouTubeRoomWatchers = 12525;
    /// <summary>YouTubeRoomSettingsEvent (Arcturus 8003).</summary>
    public const uint YouTubeRoomSettings = 12526;
    /// <summary>HousekeepingUserDetailEvent (Arcturus 9200).</summary>
    public const uint HousekeepingUserDetail = 12527;
    /// <summary>HousekeepingActionResultEvent (Arcturus 9201).</summary>
    public const uint HousekeepingActionResult = 12528;
    /// <summary>HousekeepingRoomDetailEvent (Arcturus 9202).</summary>
    public const uint HousekeepingRoomDetail = 12529;
    /// <summary>HousekeepingRoomListEvent (Arcturus 9203).</summary>
    public const uint HousekeepingRoomList = 12530;
    /// <summary>HousekeepingDashboardEvent (Arcturus 9204).</summary>
    public const uint HousekeepingDashboard = 12531;
    /// <summary>HousekeepingActionLogEvent (Arcturus 9205).</summary>
    public const uint HousekeepingActionLog = 12532;
    /// <summary>BadgeLeaderboardEvent (Arcturus 9370).</summary>
    public const uint BadgeLeaderboard = 12533;
    /// <summary>BadgeAdminPageEvent (Arcturus 9380).</summary>
    public const uint BadgeAdminPage = 12534;
    /// <summary>BadgeAdminResultEvent (Arcturus 9381).</summary>
    public const uint BadgeAdminResult = 12535;
    /// <summary>RareValuesEvent (Arcturus 9400).</summary>
    public const uint RareValues = 12536;
    /// <summary>WheelDataEvent (Arcturus 9401).</summary>
    public const uint WheelData = 12537;
    /// <summary>WheelResultEvent (Arcturus 9402).</summary>
    public const uint WheelResult = 12538;
    /// <summary>WheelRecentWinsEvent (Arcturus 9403).</summary>
    public const uint WheelRecentWins = 12539;
    /// <summary>WheelAdminPrizesEvent (Arcturus 9404).</summary>
    public const uint WheelAdminPrizes = 12540;
    /// <summary>SoundboardSettingsEvent (Arcturus 9405).</summary>
    public const uint SoundboardSettings = 12541;
    /// <summary>SoundboardPlayEvent (Arcturus 9406).</summary>
    public const uint SoundboardPlay = 12542;
    /// <summary>HotelViewLandingEvent (Arcturus 9409).</summary>
    public const uint HotelViewLanding = 12543;
    /// <summary>ReceptionImagesEvent (Arcturus 9418).</summary>
    public const uint ReceptionImages = 12544;
    /// <summary>ReceptionImageResultEvent (Arcturus 9419).</summary>
    public const uint ReceptionImageResult = 12545;
    /// <summary>SoundboardPlayDeniedEvent (Arcturus 9440).</summary>
    public const uint SoundboardPlayDenied = 12546;
    /// <summary>SoundboardCatalogEvent (Arcturus 9441).</summary>
    public const uint SoundboardCatalog = 12547;
    /// <summary>SoundboardCatalogResultEvent (Arcturus 9442).</summary>
    public const uint SoundboardCatalogResult = 12548;
    /// <summary>CustomBadgesEvent (Arcturus 9450).</summary>
    public const uint CustomBadges = 12549;
    /// <summary>CustomBadgeResultEvent (Arcturus 9451).</summary>
    public const uint CustomBadgeResult = 12550;
    /// <summary>CustomBadgeTextsEvent (Arcturus 9452).</summary>
    public const uint CustomBadgeTexts = 12551;
    /// <summary>CreditsChallengeEvent (Arcturus 9460).</summary>
    public const uint CreditsChallenge = 12552;
    /// <summary>EmuStatsEvent (Arcturus 9470).</summary>
    public const uint EmuStats = 12553;
    /// <summary>FurniEditorSearchResultEvent (Arcturus 10040).</summary>
    public const uint FurniEditorSearchResult = 12554;
    /// <summary>FurniEditorDetailResultEvent (Arcturus 10041).</summary>
    public const uint FurniEditorDetailResult = 12555;
    /// <summary>FurniEditorInteractionsResultEvent (Arcturus 10043).</summary>
    public const uint FurniEditorInteractionsResult = 12556;
    /// <summary>FurniEditorResultEvent (Arcturus 10044).</summary>
    public const uint FurniEditorResult = 12557;
    /// <summary>FurniEditorImportTextResultEvent (Arcturus 10049).</summary>
    public const uint FurniEditorImportTextResult = 12558;
    /// <summary>CatalogAdminResultEvent (Arcturus 10059).</summary>
    public const uint CatalogAdminResult = 12559;
    /// <summary>CatalogAdminOfferDetailsEvent (Arcturus 10062).</summary>
    public const uint CatalogAdminOfferDetails = 12560;
    /// <summary>CatalogAdminPageDetailsEvent (Arcturus 10063).</summary>
    public const uint CatalogAdminPageDetails = 12561;
    /// <summary>CatalogStudioSessionEvent (Arcturus 10067).</summary>
    public const uint CatalogStudioSession = 12562;
    /// <summary>CatalogStudioHistoryEvent (Arcturus 10071).</summary>
    public const uint CatalogStudioHistory = 12563;
    /// <summary>CatalogStudioUndoEvent (Arcturus 10072).</summary>
    public const uint CatalogStudioUndo = 12564;
    /// <summary>CatalogStudioValidationEvent (Arcturus 10073).</summary>
    public const uint CatalogStudioValidation = 12565;
    /// <summary>CatalogStudioDocumentResultEvent (Arcturus 10078).</summary>
    public const uint CatalogStudioDocumentResult = 12566;
    /// <summary>RoomUnitCustomizationEvent (Arcturus 3920).</summary>
    public const uint RoomUnitCustomization = 12567;
    /// <summary>GuestStatusEvent (OlympusPlus only).</summary>
    public const uint GuestStatus = 12568;
    /// <summary>GuestPromptEvent (OlympusPlus only).</summary>
    public const uint GuestPrompt = 12569;
}

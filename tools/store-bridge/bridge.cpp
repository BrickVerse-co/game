// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
#include <string>
#include <cstdint>
#define BV_EXPORT extern "C" __declspec(dllexport)
static std::string account;
BV_EXPORT const char* bv_account() { return account.c_str(); }

#ifdef BV_STEAM
#include <steam/steam_api.h>
#include "steam_lobbies.h"
BV_EXPORT int bv_init(uint32_t app) {
    if (!app || !SteamAPI_Init()) return 0;
    if (SteamUtils()->GetAppID() != app) { SteamAPI_Shutdown(); return 0; }
    rooms = new SteamRooms();
    return 1;
}
BV_EXPORT void bv_tick() {
    SteamAPI_RunCallbacks();
    account = SteamUser()->BLoggedOn() ? std::to_string(SteamUser()->GetSteamID().ConvertToUint64()) : "";
}
BV_EXPORT int bv_login() { return SteamUser()->BLoggedOn(); }
BV_EXPORT int bv_friends() {
    if (!SteamUtils()->IsOverlayEnabled()) return 0;
    SteamFriends()->ActivateGameOverlay("Friends");
    return 1;
}
BV_EXPORT int bv_presence(const char* status) { return SteamFriends()->SetRichPresence("status", status); }
BV_EXPORT int bv_unlock(const char* id) {
    return SteamUserStats()->SetAchievement(id) && SteamUserStats()->StoreStats();
}
BV_EXPORT void bv_stop() { bv_leave(); delete rooms; rooms = nullptr; SteamAPI_Shutdown(); }
#else
#include "eos_config.h"
#include <eos_sdk.h>
#include <eos_auth.h>
#include <eos_ui.h>
static EOS_HPlatform platform = nullptr;
static EOS_EpicAccountId user = nullptr;
static bool pending;
BV_EXPORT int bv_init(uint32_t app) {
    if (app) return 0;
    EOS_InitializeOptions init{};
    init.ApiVersion = EOS_INITIALIZE_API_LATEST;
    init.ProductName = "BrickVerse";
    init.ProductVersion = "1.0";
    if (EOS_Initialize(&init) != EOS_Success) return 0;
    EOS_Platform_Options p{};
    p.ApiVersion = EOS_PLATFORM_OPTIONS_API_LATEST;
    p.ProductId = PRODUCT_ID;
    p.SandboxId = SANDBOX_ID;
    p.DeploymentId = DEPLOYMENT_ID;
    p.ClientCredentials.ClientId = GAME_CLIENT_ID;
    p.ClientCredentials.ClientSecret = GAME_CLIENT_SECRET;
    platform = EOS_Platform_Create(&p);
    if (!platform) EOS_Shutdown();
    return platform != nullptr;
}
BV_EXPORT void bv_tick() {
    EOS_Platform_Tick(platform);
    if (user && EOS_Auth_GetLoginStatus(EOS_Platform_GetAuthInterface(platform), user) != EOS_LS_LoggedIn) {
        user = nullptr;
        account.clear();
    }
}
static void EOS_CALL loggedIn(const EOS_Auth_LoginCallbackInfo* result) {
    pending = false;
    if (result->ResultCode != EOS_Success) return;
    user = result->LocalUserId;
    char buffer[EOS_EPICACCOUNTID_MAX_LENGTH + 1]{};
    int32_t size = sizeof(buffer);
    if (EOS_EpicAccountId_ToString(user, buffer, &size) == EOS_Success) account = buffer;
}
BV_EXPORT int bv_login() {
    if (pending || user) return 0;
    EOS_Auth_Credentials credentials{};
    credentials.ApiVersion = EOS_AUTH_CREDENTIALS_API_LATEST;
    credentials.Type = EOS_LCT_AccountPortal;
    EOS_Auth_LoginOptions options{};
    options.ApiVersion = EOS_AUTH_LOGIN_API_LATEST;
    options.Credentials = &credentials;
    options.ScopeFlags = static_cast<EOS_EAuthScopeFlags>(EOS_AS_BasicProfile | EOS_AS_FriendsList);
    pending = true;
    EOS_Auth_Login(EOS_Platform_GetAuthInterface(platform), &options, nullptr, loggedIn);
    return 1;
}
static void EOS_CALL shown(const EOS_UI_ShowFriendsCallbackInfo*) {}
BV_EXPORT int bv_friends() {
    if (!user) return 0;
    EOS_UI_ShowFriendsOptions options{};
    options.ApiVersion = EOS_UI_SHOWFRIENDS_API_LATEST;
    options.LocalUserId = user;
    EOS_UI_ShowFriends(EOS_Platform_GetUIInterface(platform), &options, nullptr, shown);
    return 1;
}
BV_EXPORT int bv_presence(const char*) { return 0; }
BV_EXPORT int bv_unlock(const char*) { return 0; }
BV_EXPORT void bv_stop() { EOS_Platform_Release(platform); EOS_Shutdown(); }
#endif

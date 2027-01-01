# Cloudworks for desktop exports

Publish the world, then select **Export client → General → BrickVerse → Cloudworks**. The exported client signs in and starts the packaged world locally. Build a menu in client scripts and guard gameplay startup with `Cloudworks.IsMenu`. The menu runs all packaged client scripts, so keep secrets and authoritative logic on the server. Updating this menu requires a new export.

## Luau

Connect these functions to your own buttons. Wrap calls in `pcall` to show failures and disable controls while `Cloudworks.Busy` is true.

```luau
if not Cloudworks.IsMenu then return end

local function host()
    local code = Cloudworks:CreateLobbyAsync()
    print("Invite code", code)
end

local function join(code)
    Cloudworks:JoinLobbyAsync(code)
    print("Players", Cloudworks.MemberCount)
end

local function play()
    if Cloudworks.LobbyCode ~= "" and not Cloudworks.IsHost then
        Cloudworks:RefreshLobbyAsync()
        if Cloudworks.ServerId == "" then
            print("Waiting for host")
            return
        end
    end
    Cloudworks:MatchmakeAsync()
end
```

- Solo players can call `MatchmakeAsync()` directly. To target a specific server in this world, call `JoinServerAsync(serverId)`.
- The host starts matchmaking. Guests call `RefreshLobbyAsync()` to update the count and server ID, then choose Play to follow the host. Guests always follow the assigned server. Each client obtains its own credentials. A lobby does not reserve server slots.
- Share the invite code privately. Lobbies expire after 30 minutes. `LeaveLobbyAsync()` removes a guest or closes the lobby for everyone if called by the host. Creating another lobby replaces the host’s previous one in the same world.

## Room browser and match start

An authenticated BrickVerse client may use rooms in the current world, including during hosted play. `UsesBrickVerse` identifies this mode. A direct join token alone does not authenticate account API calls. The export menu runs before the first match. Never call match start unconditionally on world load.

```luau
local function browse()
    Cloudworks:ListLobbiesAsync()
    for i = 1, Cloudworks.RoomCount do
        print(Cloudworks:GetRoomMode(i), Cloudworks:GetRoomCode(i),
            Cloudworks:GetRoomSize(i), Cloudworks:GetRoomCapacity(i))
    end
end

local function hostRanked()
    return Cloudworks:CreateRoomAsync("Control", 10, true)
end

local function startWhenReady()
    Cloudworks:RefreshLobbyAsync()
    if not Cloudworks.IsHost then return end
    Cloudworks:LockLobbyAsync(true)
    if Cloudworks.MemberCount >= 2 and Cloudworks.ReadyCount == Cloudworks.MemberCount then
        Cloudworks:MatchmakeAsync()
    else
        Cloudworks:LockLobbyAsync(false)
    end
end
```

The final argument of `CreateRoomAsync` controls listing. The server caps capacity at the world limit. Discovery returns up to 50 recent rooms, excluding locked, full and assigned rooms. The game mode labels the lobby. It does not select a dedicated game process or enforce ranked rules.

Guests join with `JoinLobbyAsync(code)`. Everyone can toggle `SetReadyAsync(true)` or `SetReadyAsync(false)`. Refresh periodically while the menu is visible. Read `GameMode`, `Capacity`, `Locked`, `HostId`, `GetMemberId(i)` and `IsMemberReady(id)`. Indexes start at 1. The host can call `KickMemberAsync(id)`. Removal is not a ban. Guests can rejoin an unlocked lobby. Room snapshots are available as `LobbyJson`. Refreshes are explicit and disconnected players remain until removed, they leave, or the room expires.

## Bring your own server

In **General → Own server**, enter a public endpoint with a trusted certificate. Choose one protocol per build. Clients start locally without BrickVerse sign-in. No BrickVerse credentials, automatic world replication or server scripts are sent to your endpoint.

| Transport | Endpoint | Payload | Delivery |
| --- | --- | --- | --- |
| WebSocket | `wss://play.example.com/game` | 16,384 bytes | Reliable and ordered |
| DTLS over UDP | `dtls://play.example.com:24221` | 1,100 bytes | Loss and reordering possible |

```luau
local function connect()
    if not Cloudworks.UsesCustomServer then return end
    if not Cloudworks:ConnectAsync() then
        warn(Cloudworks.TransportError)
        return
    end
    Cloudworks:SendPacket("hello 1")
end

local function readFrame()
    for i = 1, math.min(Cloudworks.PendingPackets, 32) do
        local packet = Cloudworks:ReceivePacket()
        if packet ~= "" then print(packet) end
    end
end
```

Call `connect` from Play and `readFrame` each frame. Check `ConnectionState`, `UsesDatagrams`, `PacketLimit` and the return value of `SendPacket`. Call `Disconnect()` to leave. Use UTF-8 messages. Supply your own session authentication, lobby and matchmaking protocol. For an FPS, send numbered input commands, validate movement and hits on the server, discard stale snapshots and reconcile local prediction. A DTLS send only queues a datagram. Acknowledge critical actions in your protocol.

## Steam and Epic distribution

Choose networking independently of **Stores**. Use **Save profile** to keep a project's export choices on the current computer. Never enter secrets into the profile or endpoint.

### Local builds without partner accounts

Select Steam or Epic Games under **Stores** and leave upload generation and native integration off. No partner IDs, vendor SDK or store login are required for this build. Use the same workflow with BrickVerse hosting or your own WebSocket or DTLS server. BrickVerse-hosted games still require a BrickVerse sign-in.

Read `Cloudworks.DistributionChannel` for `Direct`, `Steam` or `Epic`. To expose a public link in `Cloudworks.StorePage`, enter an existing public Steam App ID or an Epic store page slug. Leaving the field blank returns an empty string. These are packaged metadata, never proof of ownership or login.

### Preparing uploads

- **Generate SteamPipe VDF** requires App and Depot IDs. The build produces a [SteamPipe VDF](https://partner.steamgames.com/doc/sdk/uploading) beside the game. Review it and run `run_app_build` with the absolute VDF path from an authenticated SteamCMD session. Choose a test branch in Steamworks.
- **Generate Epic upload script** requires organization, product and artifact IDs. Review the neighboring PowerShell script. Run it with [BuildPatchTool](https://dev.epicgames.com/docs/epic-games-store/publishing-tools/uploading-binaries/bpt-instructions-170) on PATH and BPT_CLIENT_ID and BPT_CLIENT_SECRET supplied by your publishing environment. Never distribute these credentials.
- Both workflows stage upload files. Release approval, storefront configuration, pricing and live promotion happen in the partner dashboard. Check the launch executable and test a private build before promotion.

### Optional Windows x64 runtime SDKs

[Epic offers a public SDK download](https://onlineservices.epicgames.com/en-US/sdk) under its [free EOS license](https://onlineservices.epicgames.com/licensing). Account Services requires an Epic product and client configuration. [Valve’s SDK download](https://partner.steamgames.com/downloads/list) requires Steamworks sign-in. [Valve’s public networking library](https://github.com/ValveSoftware/GameNetworkingSockets) is separate from Steamworks. Cloudworks uses Godot transports and has no dependency on that library.

The source in `tools/store-bridge` requires CMake, a Windows x64 C++ toolchain and the selected vendor SDK. Build one bridge per channel in a separate build directory. The SDKs and credentials are not bundled.

```powershell
cmake -S tools/store-bridge -B build-steam -A x64 -DSTEAM_SDK=C:/SDKs/steamworks/sdk
cmake --build build-steam --config Release
cmake -S tools/store-bridge -B build-epic -A x64 -DEOS_SDK=C:/SDKs/EOS/SDK -DEOS_CONFIG=C:/Private/eos_config.h
cmake --build build-epic --config Release
```

For Epic, copy `eos_config.h.in` outside the repository, replace the placeholders and remove the error directive. Compiled client credentials are recoverable from the game. Use only a restricted distributable game-client policy. Never use deployment, server or BuildPatchTool secrets. Configure Epic Account Services and friends permissions for your app. In **Stores**, enable native integration and choose the corresponding Release directory. The exporter copies only the bridge and selected redistributable.

Check `PlatformAvailable` and `PlatformProvider`. Steam clients launched by Steam expose `PlatformAccountId`, `ShowFriends()`, `SetSteamPresence(text)` and `UnlockSteamAchievement(id)`. For Epic, call `SignInToPlatform()` on a user action to open the account portal. Wait for a nonempty account ID before requesting `ShowFriends()`. A successful request is not a completion event. Account IDs are display identifiers, never authentication proofs. The SDK adapters do not implement Steam or EOS matchmaking, entitlement verification or anti-cheat.

## Deployment checks

Apply the backend migrations in order, including `20261231080000_store_links`, `20261231080100_cloudworks` and `20261231080200_lobby_options`. Regenerate Prisma, deploy the API, then publish the updated desktop runtimes. On existing Creator installations use **Runtime → Download or update stable runtime** or choose a local runtime built from this source.

Before release, use two signed-in accounts to verify a private invite, lobby discovery, locking and a host-led match. Verify both accounts reach the same server. For custom hosting, test a trusted endpoint, an invalid certificate, network loss and reconnection. Test native sign-in and overlays in a private storefront build using your own SDK and partner configuration.

## Steamworks 1.65 parties

For this workspace Creator detects the Windows x64 bridge in `bin/store-165/build/Release`. That directory is local and ignored by Git. To rebuild, extract the SDK to `bin/store-165/sdk`, then run the CMake Steam commands above with `-B bin/store-165/build` and the absolute SDK directory. Under **Stores → Steam**, enter your actual App ID and enable **Include Steamworks**. You only need a Depot ID for generating upload files. Launch the game through Steam for the configured app. The bridge checks that the current Steam app matches the exported App ID.

Use Steam lobby IDs as strings to preserve all 64 bits. The Steam party and the authoritative game server are independent. A successful create or join call means the request was submitted. Wait for `SteamLobbyBusy` to clear, then check `SteamLobbyId` and `SteamLobbyError`.

```luau
local function createParty()
    if Cloudworks.PlatformProvider == "Steam" and Cloudworks.PlatformAvailable then
        return Cloudworks:CreateSteamLobby(8, false)
    end
end

local function invite()
    if Cloudworks.SteamLobbyId ~= "" then
        return Cloudworks:InviteSteamFriends()
    end
end

local function acceptParty()
    local id = Cloudworks.SteamInviteId
    if id ~= "" and Cloudworks.SteamLobbyId == "" then
        return Cloudworks:JoinSteamLobby(id)
    end
end
```

Call these from separate actions. The second argument of `CreateSteamLobby` selects public visibility when true. Steam invitation callbacks and the Steam launch argument `+connect_lobby` populate `SteamInviteId`. Leave the current party with `LeaveSteamLobby()` before joining another. Read `SteamLobbyOwnerId`, `SteamMemberCount` and `GetSteamMemberId(i)` with one-based indexing.

For a private cross-service party, the same player should own both the Steam lobby and a BrickVerse room. Call `ShareRoomWithSteam()` to publish the room code in Steam lobby metadata. Guests can read `SteamRoomCode` and choose `JoinLobbyAsync(code)` after the metadata arrives. Anyone able to see the metadata may learn the invite code. Never place join tokens in lobby data. For custom servers, use the party ID as a grouping hint and authenticate each user independently.

## Export access and release rollout

All new desktop exports, including package-only and custom network builds, require online Creator authorization. Open **Access**, review the **Exported World Policies**, and accept them for that build. The account must be active and ID verified. For linked games the publisher must also have access to publish the world. Verify identity at [BrickVerse verification](https://brickverse.gg/giv). Player login has no creator verification requirement.

Before deploying, review the initial policy text in the backend’s `src/services/export-policy.ts`. Increment its version whenever the terms change. Apply `20261231080300_creator_exports`, regenerate Prisma, configure export signing, deploy the API, and ship matching Creator and desktop runtimes. Replace stale runtime caches. Existing unsigned games require a fresh export to work with the new player. Older players do not enforce the new rule.

The API expects `BV_EXPORT_PRIVATE_KEY` as base64 PKCS#8 DER for an ECDSA P-256 key. The local backend’s ignored `.env.local` contains the development key. Use a separate production key in the deployment secret manager and pin the corresponding base64 SubjectPublicKeyInfo DER in `ExportSignature.cs` before building production clients. Never distribute a private key. Preserve previous trusted public keys when introducing rotation if older builds must remain playable.

Creator sends a SHA-256 package fingerprint, size and export metadata. The API signs a domain-separated digest once per authorization, within an hour. The player verifies the ZIP comment signature before loading a package. It can verify offline. This is independent of executable code signing and does not inspect the submitted game, prevent player modifications or revoke already-issued offline signatures.

The `creator_exports` table tracks the account and world IDs, timestamp, terms version, build version, platform, channel, networking mode, size, fingerprint and outcome. A staff session can request `GET /api/v3/creator/exports/analytics` for 30-day totals. AUTHORIZED and SIGNED are recorded by the server. COMPLETED, CANCELED and FAILED are client-reported. An interrupted build may stay AUTHORIZED or SIGNED. This tracks builds, not installs or gameplay.

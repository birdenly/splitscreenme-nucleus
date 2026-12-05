#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <iostream>
#include <mutex>
#include <queue>
#include <string>
#include <thread>
#include <vector>

namespace {

using FnSteamAPI_Init = bool(__cdecl*)();
using FnSteamAPI_InitFlat = int(__cdecl*)(char* pszOutErrMsg);
using FnSteamAPI_Shutdown = void(__cdecl*)();
using FnSteamAPI_RunCallbacks = void(__cdecl*)();
using FnSteamUserStatsGetter = void*(__cdecl*)();
using FnSteamAppsGetter = void*(__cdecl*)();
using FnBIsSubscribedApp = bool(__cdecl*)(void* self, uint32_t appID);

using FnRequestCurrentStats = bool(__cdecl*)(void* self);
using FnGetNumAchievements = uint32_t(__cdecl*)(void* self);
using FnGetAchievementName = const char*(__cdecl*)(void* self, uint32_t iAchievement);
using FnGetAchievementDisplayAttribute = const char*(__cdecl*)(void* self, const char* pchName, const char* pchKey);
using FnGetAchievement = bool(__cdecl*)(void* self, const char* pchName, bool* pbAchieved);
using FnSetAchievement = bool(__cdecl*)(void* self, const char* pchName);
using FnStoreStats = bool(__cdecl*)(void* self);

struct SteamApi {
    HMODULE mod = nullptr;
    FnSteamAPI_Init init = nullptr;
    FnSteamAPI_InitFlat initFlat = nullptr;
    FnSteamAPI_Shutdown shutdown = nullptr;
    FnSteamAPI_RunCallbacks runCallbacks = nullptr;
    FnSteamUserStatsGetter getUserStats = nullptr;
    FnSteamAppsGetter getSteamApps = nullptr;
    FnBIsSubscribedApp isSubscribedApp = nullptr;

    FnRequestCurrentStats requestCurrentStats = nullptr;
    FnGetNumAchievements getNumAchievements = nullptr;
    FnGetAchievementName getAchievementName = nullptr;
    FnGetAchievementDisplayAttribute getDisplayAttribute = nullptr;
    FnGetAchievement getAchievement = nullptr;
    FnSetAchievement setAchievement = nullptr;
    FnStoreStats storeStats = nullptr;
};

static std::string JsonEscape(const char* s) {
    if (!s) return "";
    std::string out;
    out.reserve(strlen(s) + 16);
    for (const unsigned char* p = reinterpret_cast<const unsigned char*>(s); *p; ++p) {
        unsigned char c = *p;
        switch (c) {
            case '\"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            default:
                if (c < 0x20) {
                    char buf[8];
                    std::snprintf(buf, sizeof(buf), "\\u%04x", c);
                    out += buf;
                } else {
                    out.push_back(static_cast<char>(c));
                }
                break;
        }
    }
    return out;
}

static bool LoadSteamApi(const std::wstring& dllPath, SteamApi& api) {
    std::wstring dir;
    size_t slash = dllPath.find_last_of(L"\\/");
    if (slash != std::wstring::npos) {
        dir = dllPath.substr(0, slash);
        SetDllDirectoryW(dir.c_str());
    }

    api.mod = LoadLibraryW(dllPath.c_str());
    SetDllDirectoryW(nullptr);
    if (!api.mod) {
        return false;
    }

    api.init = reinterpret_cast<FnSteamAPI_Init>(GetProcAddress(api.mod, "SteamAPI_Init"));
    api.initFlat = reinterpret_cast<FnSteamAPI_InitFlat>(GetProcAddress(api.mod, "SteamAPI_InitFlat"));
    api.shutdown = reinterpret_cast<FnSteamAPI_Shutdown>(GetProcAddress(api.mod, "SteamAPI_Shutdown"));
    api.runCallbacks = reinterpret_cast<FnSteamAPI_RunCallbacks>(GetProcAddress(api.mod, "SteamAPI_RunCallbacks"));

    const char* getters[] = {
        "SteamAPI_SteamUserStats_v013",
        "SteamAPI_SteamUserStats_v012",
        "SteamAPI_SteamUserStats_v011",
        "SteamUserStats"
    };
    for (const char* name : getters) {
        api.getUserStats = reinterpret_cast<FnSteamUserStatsGetter>(GetProcAddress(api.mod, name));
        if (api.getUserStats) break;
    }

    const char* appsGetters[] = {
        "SteamAPI_SteamApps_v009",
        "SteamAPI_SteamApps_v008",
        "SteamAPI_SteamApps_v007",
        "SteamApps"
    };
    for (const char* name : appsGetters) {
        api.getSteamApps = reinterpret_cast<FnSteamAppsGetter>(GetProcAddress(api.mod, name));
        if (api.getSteamApps) break;
    }
    api.isSubscribedApp = reinterpret_cast<FnBIsSubscribedApp>(
        GetProcAddress(api.mod, "SteamAPI_ISteamApps_BIsSubscribedApp"));

    api.requestCurrentStats = reinterpret_cast<FnRequestCurrentStats>(
        GetProcAddress(api.mod, "SteamAPI_ISteamUserStats_RequestCurrentStats"));
    api.getNumAchievements = reinterpret_cast<FnGetNumAchievements>(
        GetProcAddress(api.mod, "SteamAPI_ISteamUserStats_GetNumAchievements"));
    api.getAchievementName = reinterpret_cast<FnGetAchievementName>(
        GetProcAddress(api.mod, "SteamAPI_ISteamUserStats_GetAchievementName"));
    api.getDisplayAttribute = reinterpret_cast<FnGetAchievementDisplayAttribute>(
        GetProcAddress(api.mod, "SteamAPI_ISteamUserStats_GetAchievementDisplayAttribute"));
    api.getAchievement = reinterpret_cast<FnGetAchievement>(
        GetProcAddress(api.mod, "SteamAPI_ISteamUserStats_GetAchievement"));
    api.setAchievement = reinterpret_cast<FnSetAchievement>(
        GetProcAddress(api.mod, "SteamAPI_ISteamUserStats_SetAchievement"));
    api.storeStats = reinterpret_cast<FnStoreStats>(
        GetProcAddress(api.mod, "SteamAPI_ISteamUserStats_StoreStats"));

    return (api.init != nullptr || api.initFlat != nullptr) && api.shutdown != nullptr;
}

static bool DumpAchievementSchema(const SteamApi& api, void* stats, const std::wstring& outPath, uint32_t& outCount) {
    outCount = 0;
    if (!stats || !api.getNumAchievements || !api.getAchievementName) {
        return false;
    }

    uint32_t count = api.getNumAchievements(stats);
    std::string json;
    json.reserve(count * 160 + 16);
    json += "[\n";

    for (uint32_t i = 0; i < count; ++i) {
        const char* apiName = api.getAchievementName(stats, i);
        if (!apiName || !apiName[0]) continue;

        const char* disp = api.getDisplayAttribute ? api.getDisplayAttribute(stats, apiName, "name") : apiName;
        const char* desc = api.getDisplayAttribute ? api.getDisplayAttribute(stats, apiName, "desc") : "";
        const char* hid = api.getDisplayAttribute ? api.getDisplayAttribute(stats, apiName, "hidden") : "0";
        int hiddenVal = (hid && std::strcmp(hid, "1") == 0) ? 1 : 0;
        bool unlocked = false;
        if (api.getAchievement) {
            api.getAchievement(stats, apiName, &unlocked);
        }

        if (outCount > 0) json += ",\n";
        json += "  {\n";
        json += "    \"name\": \"" + JsonEscape(apiName) + "\",\n";
        json += "    \"displayName\": \"" + JsonEscape(disp && disp[0] ? disp : apiName) + "\",\n";
        json += "    \"description\": \"" + JsonEscape(desc ? desc : "") + "\",\n";
        json += "    \"hidden\": " + std::to_string(hiddenVal) + ",\n";
        json += "    \"unlocked\": " + std::string(unlocked ? "true" : "false") + "\n";
        json += "  }";
        ++outCount;
    }

    json += "\n]\n";

    HANDLE hFile = CreateFileW(outPath.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE) {
        return false;
    }
    DWORD written = 0;
    BOOL ok = WriteFile(hFile, json.data(), static_cast<DWORD>(json.size()), &written, nullptr);
    CloseHandle(hFile);
    return ok && written == json.size();
}

static void EmitLine(const std::string& line) {
    std::cout << line << "\n" << std::flush;
}

} // namespace

int wmain(int argc, wchar_t* argv[]) {
    std::wstring appId;
    std::wstring dllPath;
    std::wstring schemaOut;
    DWORD parentPid = 0;
    bool syncAchievements = false;
    bool dumpOnly = false;

    for (int i = 1; i < argc; ++i) {
        std::wstring arg = argv[i];
        if (arg == L"--appid" && i + 1 < argc) {
            appId = argv[++i];
        } else if (arg == L"--dll" && i + 1 < argc) {
            dllPath = argv[++i];
        } else if (arg == L"--schema-out" && i + 1 < argc) {
            schemaOut = argv[++i];
        } else if (arg == L"--parent-pid" && i + 1 < argc) {
            parentPid = static_cast<DWORD>(_wtoi(argv[++i]));
        } else if (arg == L"--sync-achievements") {
            syncAchievements = true;
        } else if (arg == L"--dump-only") {
            dumpOnly = true;
        }
    }

    if (appId.empty() || dllPath.empty()) {
        EmitLine("ERROR:Missing --appid or --dll");
        return 1;
    }

    SetEnvironmentVariableW(L"SteamAppId", appId.c_str());
    SetEnvironmentVariableW(L"SteamGameId", appId.c_str());

    SteamApi api;
    if (!LoadSteamApi(dllPath, api)) {
        EmitLine("ERROR:Failed to load steam_api DLL (err=" + std::to_string(GetLastError()) + ")");
        return 2;
    }

    bool initOk = false;
    if (api.init) {
        initOk = api.init();
    } else if (api.initFlat) {
        char errBuf[1024] = {};
        initOk = (api.initFlat(errBuf) == 0);
    }

    if (!initOk) {
        EmitLine("ERROR:SteamAPI_Init failed");
        FreeLibrary(api.mod);
        return 3;
    }

    uint32_t numericAppId = static_cast<uint32_t>(_wtoi(appId.c_str()));
    if (numericAppId > 0 && api.getSteamApps && api.isSubscribedApp) {
        void* apps = api.getSteamApps();
        if (apps && !api.isSubscribedApp(apps, numericAppId)) {
            EmitLine("ERROR:NotOwned");
            api.shutdown();
            FreeLibrary(api.mod);
            return 4;
        }
    }

    void* stats = api.getUserStats ? api.getUserStats() : nullptr;
    if (stats && api.requestCurrentStats) {
        api.requestCurrentStats(stats);
    }

    // Pump callbacks briefly so Steam delivers user stats/achievements.
    const DWORD waitStart = GetTickCount();
    while (GetTickCount() - waitStart < 2000) {
        if (api.runCallbacks) api.runCallbacks();
        if (stats && api.getNumAchievements && (GetTickCount() - waitStart >= 350)) {
            if (api.getNumAchievements(stats) > 0) break;
        }
        Sleep(50);
    }

    if (!schemaOut.empty()) {
        uint32_t count = 0;
        if (DumpAchievementSchema(api, stats, schemaOut, count)) {
            EmitLine("SCHEMA_READY " + std::to_string(count));
        } else {
            EmitLine("SCHEMA_UNAVAILABLE");
        }
    }

    EmitLine("READY");

    if (dumpOnly) {
        api.shutdown();
        FreeLibrary(api.mod);
        return 0;
    }

    HANDLE hParent = nullptr;
    if (parentPid != 0) {
        hParent = OpenProcess(SYNCHRONIZE, FALSE, parentPid);
    }

    std::mutex cmdMutex;
    std::queue<std::string> cmdQueue;
    bool stdinClosed = false;

    std::thread reader([&]() {
        std::string line;
        while (std::getline(std::cin, line)) {
            if (!line.empty() && line.back() == '\r') {
                line.pop_back();
            }
            if (line.empty()) continue;
            std::lock_guard<std::mutex> lock(cmdMutex);
            cmdQueue.push(line);
            if (line == "QUIT") break;
        }
        std::lock_guard<std::mutex> lock(cmdMutex);
        stdinClosed = true;
    });

    bool running = true;
    while (running) {
        if (api.runCallbacks) {
            api.runCallbacks();
        }

        if (hParent && WaitForSingleObject(hParent, 0) == WAIT_OBJECT_0) {
            break;
        }

        std::vector<std::string> batch;
        bool closed = false;
        {
            std::lock_guard<std::mutex> lock(cmdMutex);
            while (!cmdQueue.empty()) {
                batch.push_back(std::move(cmdQueue.front()));
                cmdQueue.pop();
            }
            closed = stdinClosed;
        }

        for (const std::string& cmd : batch) {
            if (cmd == "QUIT") {
                running = false;
                break;
            }
            if (syncAchievements && cmd.rfind("UNLOCK ", 0) == 0) {
                std::string achId = cmd.substr(7);
                if (achId.empty() || !stats || !api.setAchievement || !api.storeStats) {
                    EmitLine("FAILED " + achId);
                    continue;
                }
                bool alreadyEarned = false;
                if (api.getAchievement && api.getAchievement(stats, achId.c_str(), &alreadyEarned) && alreadyEarned) {
                    EmitLine("ALREADY " + achId);
                    continue;
                }
                if (api.setAchievement(stats, achId.c_str()) && api.storeStats(stats)) {
                    EmitLine("UNLOCKED " + achId);
                } else {
                    EmitLine("FAILED " + achId);
                }
            }
        }

        if (!running || (closed && batch.empty())) {
            break;
        }

        Sleep(150);
    }

    if (hParent) {
        CloseHandle(hParent);
    }

    api.shutdown();
    FreeLibrary(api.mod);

    if (reader.joinable()) {
        reader.detach();
    }

    return 0;
}

#include "hmd_driver_loader.h"

#include <bcrypt.h>
#include <shlwapi.h>

#include <format>
#include <fstream>
#include <iterator>
#include <string>
#include <vector>

#define HMD_DLL_NAME L"driver_playstation_vr2_orig.dll"
// Just in case people fuck up renaming a file, somehow.
#define HMD_DLL_NAME_ALT L"driver_playstation_vr2_orig.dll.dll"

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace psvr2_toolkit {

// Allows the C++ standard library load the original HMD driver automatically for us.
class HmdDriverLoaderInitializer {
public:
  HmdDriverLoaderInitializer() { HmdDriverLoader::Instance(); }
};
HmdDriverLoaderInitializer __initializer;

HmdDriverLoader *HmdDriverLoader::m_pInstance = nullptr;

HmdDriverLoader::HmdDriverLoader() : pfnHmdDriverFactory(nullptr), m_hModule(nullptr) {
  // Attempt to load the HMD DLL with the default name.
  // If we can't, try the alternative name.
  if (!LoadHmdDll()) {
    LoadHmdDll(true);
  }
}

HmdDriverLoader *HmdDriverLoader::Instance() {
  if (!m_pInstance) {
    m_pInstance = new HmdDriverLoader;
  }

  return m_pInstance;
}

uintptr_t HmdDriverLoader::GetBaseAddress() { return reinterpret_cast<uintptr_t>(m_hModule); }

// The fixed hook offsets are only valid for this exact Sony DLL (same hash as Installer/Installieren.ps1).
bool HmdDriverLoader::IsSupportedDll() {
  wchar_t path[MAX_PATH] = {0};
  if (!m_hModule) {
    return false;
  }
  DWORD length = GetModuleFileNameW(m_hModule, path, MAX_PATH);
  if (length == 0 || length >= MAX_PATH) {
    return false;
  }

  std::ifstream file(path, std::ios::binary);
  std::vector<char> data{std::istreambuf_iterator<char>(file), {}};
  unsigned char hash[32] = {0};
  if (data.empty() || BCryptHash(BCRYPT_SHA256_ALG_HANDLE, nullptr, 0, reinterpret_cast<PUCHAR>(data.data()), static_cast<ULONG>(data.size()), hash,
                                 sizeof(hash)) != 0) {
    return false;
  }

  std::string hex;
  for (unsigned char byte : hash) {
    hex += std::format("{:02X}", byte);
  }
  return hex == "AA0E1202420FE0014D8CC0634EFD02BA23F7C292EA9099D7BEFB09B4CCFD77E6";
}

bool HmdDriverLoader::LoadHmdDll(bool useAltName) {
  wchar_t pszHmdDllPath[MAX_PATH] = {0};
  if (GetHmdDllPath(pszHmdDllPath, useAltName)) {
    m_hModule = LoadLibraryW(pszHmdDllPath);
    if (m_hModule) {
      pfnHmdDriverFactory = decltype(pfnHmdDriverFactory)(GetProcAddress(m_hModule, "HmdDriverFactory"));
      return true;
    }
  }

  return false;
}

bool HmdDriverLoader::GetHmdDllPath(wchar_t *pszHmdDllPath, bool useAltName) {
  if (!pszHmdDllPath) {
    return false;
  }

  wchar_t pszPath[MAX_PATH] = {0};
  DWORD dwLength = GetModuleFileNameW(reinterpret_cast<HINSTANCE>(&__ImageBase), pszPath, MAX_PATH);
  if (dwLength > 0 && dwLength < MAX_PATH) {
    if (PathRemoveFileSpecW(pszPath)) {
      if (PathCombineW(pszHmdDllPath, pszPath, !useAltName ? HMD_DLL_NAME : HMD_DLL_NAME_ALT)) {
        return true;
      }
    }
  }

  return false;
}

} // namespace psvr2_toolkit

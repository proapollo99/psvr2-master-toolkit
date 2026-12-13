/* Methoden-Indizes direkt aus den offiziellen C-Schnittstellen (d3d11.h / d3d12.h) - nicht geraten. */
#define CINTERFACE
#include <d3d11.h>
#include <d3d12.h>
#include <stddef.h>

const int g_idxOMSetRenderTargets        = (int)(offsetof(ID3D11DeviceContextVtbl, OMSetRenderTargets) / sizeof(void*));
const int g_idxRSSetViewports            = (int)(offsetof(ID3D11DeviceContextVtbl, RSSetViewports) / sizeof(void*));
const int g_idx12CreateRenderTargetView  = (int)(offsetof(ID3D12DeviceVtbl, CreateRenderTargetView) / sizeof(void*));
const int g_idx12OMSetRenderTargets      = (int)(offsetof(ID3D12GraphicsCommandListVtbl, OMSetRenderTargets) / sizeof(void*));

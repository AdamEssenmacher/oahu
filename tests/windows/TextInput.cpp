// Test only. Use the focused WinUI TextBox's Text Services Framework context on its UI thread.
// A synchronous edit session lets the check inspect each intermediate composition separately.
#include <windows.h>
#include <msctf.h>
#include <wrl.h>
#include <string_view>
#include <utility>

using namespace Microsoft::WRL;

#define CHECK(call) do { HRESULT hr = (call); if (FAILED(hr)) return hr; } while (0)

enum class InputMode : int { CheckFocus = -1, Insert, Compose };
static ComPtr<ITfComposition> composition;

class Edit final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, ITfEditSession, ITfCompositionSink>
{
public:
    ComPtr<ITfContext> context;
    const wchar_t* text;
    InputMode mode;

    HRESULT STDMETHODCALLTYPE OnCompositionTerminated(TfEditCookie, ITfComposition*) override
    {
        composition.Reset();
        return S_OK;
    }

    HRESULT STDMETHODCALLTYPE DoEditSession(TfEditCookie cookie) override
    {
        if (mode == InputMode::CheckFocus)
        {
            // Keyboard focus can reach the next TextBox before its text store has focus.
            ComPtr<ITfRange> range, end;
            CHECK(context->GetStart(cookie, &range));
            CHECK(context->GetEnd(cookie, &end));
            CHECK(range->ShiftEndToRange(cookie, end.Get(), TF_ANCHOR_END));
            wchar_t buffer[256];
            ULONG count = 0;
            CHECK(range->GetText(cookie, 0, buffer, ARRAYSIZE(buffer), &count));
            return std::wstring_view(buffer, count) == text ? S_OK : S_FALSE;
        }

        if (!text)
        {
            if (!composition) return E_UNEXPECTED;
            auto current = std::move(composition);
            return current->EndComposition(cookie);
        }

        ComPtr<ITfRange> range;
        if (!composition)
        {
            TF_SELECTION selection{};
            ULONG count = 0;
            CHECK(context->GetSelection(cookie, TF_DEFAULT_SELECTION, 1, &selection, &count));
            if (count != 1) return E_UNEXPECTED;
            range.Attach(selection.range);
            if (mode == InputMode::Compose)
            {
                ComPtr<ITfContextComposition> owner;
                CHECK(context.As(&owner));
                CHECK(owner->StartComposition(cookie, range.Get(), this, &composition));
                if (!composition) return E_ABORT;
            }
        }
        if (composition)
        {
            range.Reset();
            CHECK(composition->GetRange(&range));
        }
        CHECK(range->SetText(cookie, 0, text, static_cast<LONG>(wcslen(text))));
        CHECK(range->Collapse(cookie, TF_ANCHOR_END));
        TF_SELECTION caret = {range.Get(), {TF_AE_NONE, FALSE}};
        return context->SetSelection(cookie, 1, &caret);
    }
};

extern "C" __declspec(dllexport) HRESULT Input(const wchar_t* text, InputMode mode)
{
    ComPtr<ITfThreadMgr> manager;
    CHECK(CoCreateInstance(CLSID_TF_ThreadMgr, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&manager)));
    TfClientId id;
    CHECK(manager->Activate(&id));
    auto request = [&]() -> HRESULT {
        ComPtr<ITfDocumentMgr> document;
        CHECK(manager->GetFocus(&document));
        if (!document) return S_FALSE;
        auto edit = Make<Edit>();
        edit->text = text;
        edit->mode = mode;
        CHECK(document->GetTop(&edit->context));
        if (!edit->context) return S_FALSE;
        DWORD access = mode == InputMode::CheckFocus ? TF_ES_READ : TF_ES_READWRITE;
        HRESULT session;
        CHECK(edit->context->RequestEditSession(id, edit.Get(), TF_ES_SYNC | access, &session));
        return session;
    };
    auto result = request();
    manager->Deactivate();
    return result;
}

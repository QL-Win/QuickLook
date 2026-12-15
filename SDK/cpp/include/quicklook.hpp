// quicklook.hpp - QuickLook SDK for C++17, a header-only wrapper of quicklook.h
// https://github.com/QL-Win/QuickLook/blob/master/sdk/protocol/PROTOCOL.md
//
// SPDX-License-Identifier: 0BSD
//
// Link the C library (or define QUICKLOOK_IMPLEMENTATION before including this header in one file).
// Calls report failures through ql::Expected instead of throwing; only the Client constructor throws.

#pragma once

#include "quicklook.h"

#include <chrono>
#include <cstdint>
#include <filesystem>
#include <functional>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <utility>

namespace ql {

enum class Status {
    Ok = QL_OK,
    NotRunning = QL_E_NOT_RUNNING,
    Busy = QL_E_BUSY,
    Timeout = QL_E_TIMEOUT,
    Disconnected = QL_E_DISCONNECTED,
    Unsupported = QL_E_UNSUPPORTED,
    NotInstalled = QL_E_NOT_INSTALLED,
    InvalidRequest = QL_E_INVALID_REQUEST,
    UnknownOp = QL_E_UNKNOWN_OP,
    InvalidArg = QL_E_INVALID_ARG,
    NotFound = QL_E_NOT_FOUND,
    Filtered = QL_E_FILTERED,
    Internal = QL_E_INTERNAL,
    Protocol = QL_E_PROTOCOL,
    Io = QL_E_IO,
    NoMemory = QL_E_NO_MEMORY,
};

enum class Result {
    None = QL_RESULT_NONE,
    Sent = QL_RESULT_SENT,
    Opened = QL_RESULT_OPENED,
    Closed = QL_RESULT_CLOSED,
    Unchanged = QL_RESULT_UNCHANGED,
    Ignored = QL_RESULT_IGNORED,
    Superseded = QL_RESULT_SUPERSEDED,
    Done = QL_RESULT_DONE,
};

enum class EventType {
    Connected = QL_EVENT_CONNECTED,
    Disconnected = QL_EVENT_DISCONNECTED,
    PreviewClosed = QL_EVENT_PREVIEW_CLOSED,
};

enum class CloseReason {
    None = QL_CLOSE_NONE,
    Closed = QL_CLOSE_CLOSED,
    Replaced = QL_CLOSE_REPLACED,
    Detached = QL_CLOSE_DETACHED,
};

struct Event {
    EventType type;
    CloseReason reason;
};

struct State {
    bool visible = false;
    bool owned = false;
    std::filesystem::path path;
};

struct ServerInfo {
    int protocol = 0;
    std::uint32_t pid = 0;
    std::string version;
};

struct PreviewOptions {
    bool topmost = false; // toggle and open only
    bool pin = false;     // toggle and open only
    bool noWait = false;  // do not wait for the result, which is then Result::Sent

    std::uint32_t flags() const noexcept
    {
        return (topmost ? QL_PREVIEW_TOPMOST : 0u) | (pin ? QL_PREVIEW_PIN : 0u) | (noWait ? QL_PREVIEW_NO_WAIT : 0u);
    }
};

struct ClientOptions {
    std::string appName;
    std::string appVersion;
    bool keyboardHost = false; // this process handles its own keys, see PROTOCOL.md section 8
    bool v1Fallback = true;    // use the v1 pipe of older QuickLook versions
    std::chrono::milliseconds timeout{ 3000 };
};

inline const char* toString(Status status) noexcept
{
    return ql_status_string(static_cast<ql_status>(status));
}

inline const char* toString(Result result) noexcept
{
    return ql_result_string(static_cast<ql_result>(result));
}

// A value, or the status explaining why there is none
template <class T>
class Expected {
public:
    Expected(T value) : value_(std::move(value)) {}
    Expected(Status status) : status_(status) {}

    bool ok() const noexcept { return status_ == Status::Ok; }
    explicit operator bool() const noexcept { return ok(); }
    Status status() const noexcept { return status_; }

    // Throws std::bad_optional_access without a value
    const T& value() const& { return value_.value(); }
    T& value() & { return value_.value(); }
    const T& operator*() const& { return *value_; }
    const T* operator->() const { return &*value_; }
    T valueOr(T fallback) const { return value_ ? *value_ : std::move(fallback); }

private:
    Status status_ = Status::Ok;
    std::optional<T> value_;
};

namespace detail {

inline std::filesystem::path fromUtf8(const char* s)
{
#if defined(__cpp_char8_t)
    return std::filesystem::path(std::u8string(reinterpret_cast<const char8_t*>(s)));
#else
    return std::filesystem::u8path(s);
#endif
}

inline std::string toUtf8(const std::filesystem::path& path)
{
#if defined(__cpp_char8_t)
    auto s = path.u8string();
    return std::string(s.begin(), s.end());
#else
    return path.u8string();
#endif
}

} // namespace detail

// Thread-safe. QuickLook does not have to be running; the client connects on demand.
class Client {
public:
    using EventHandler = std::function<void(const Event&)>;

    explicit Client(const ClientOptions& options = {})
    {
        ql_client_options o{};
        o.struct_size = sizeof o;
        o.app_name = options.appName.empty() ? nullptr : options.appName.c_str();
        o.app_version = options.appVersion.empty() ? nullptr : options.appVersion.c_str();
        o.flags = (options.keyboardHost ? QL_CLIENT_KEYBOARD_HOST : 0u) | (options.v1Fallback ? 0u : QL_CLIENT_NO_V1_FALLBACK);
        o.timeout_ms = static_cast<std::uint32_t>(options.timeout.count());

        ql_client* client = nullptr;
        auto status = ql_client_open(&o, &client);
        if (status != QL_OK)
            throw std::runtime_error(std::string("ql_client_open failed: ") + ql_status_string(status));
        client_.reset(client);
    }

    Client(Client&& other) noexcept = default;

    Client& operator=(Client&& other) noexcept
    {
        if (this != &other) {
            // Close the client before releasing the handler it may be calling
            client_.reset();
            handler_.reset();
            client_ = std::move(other.client_);
            handler_ = std::move(other.handler_);
        }
        return *this;
    }

    Expected<Result> toggle(const std::filesystem::path& path, const PreviewOptions& options = {})
    {
        return pathCall(&ql_preview_toggle, &ql_preview_toggle_w, path, options);
    }

    Expected<Result> open(const std::filesystem::path& path, const PreviewOptions& options = {})
    {
        return pathCall(&ql_preview_open, &ql_preview_open_w, path, options);
    }

    Expected<Result> switchTo(const std::filesystem::path& path, const PreviewOptions& options = {})
    {
        return pathCall(&ql_preview_switch, &ql_preview_switch_w, path, options);
    }

    Expected<Result> close(const PreviewOptions& options = {}) { return call(&ql_preview_close, options); }
    Expected<Result> reload(const PreviewOptions& options = {}) { return call(&ql_preview_reload, options); }
    Expected<Result> fullscreen(const PreviewOptions& options = {}) { return call(&ql_preview_fullscreen, options); }
    Expected<Result> pin(const PreviewOptions& options = {}) { return call(&ql_preview_pin, options); }

    Expected<State> state()
    {
        ql_state s{};
        s.struct_size = sizeof s;
        auto status = ql_get_state(client_.get(), &s);
        if (status != QL_OK)
            return static_cast<Status>(status);

        State state;
        state.visible = s.visible != 0;
        state.owned = s.owned != 0;
        if (s.path)
            state.path = detail::fromUtf8(s.path);
        ql_state_free(&s);
        return state;
    }

    Expected<ServerInfo> serverInfo()
    {
        ql_server_info info{};
        info.struct_size = sizeof info;
        auto status = ql_get_server_info(client_.get(), &info);
        if (status != QL_OK)
            return static_cast<Status>(status);
        return ServerInfo{ info.protocol, info.pid, info.version };
    }

    // Status::Unsupported means only an older QuickLook is running; previews still work
    Status connect() { return static_cast<Status>(ql_connect(client_.get())); }

    // Message QuickLook sent with the last error
    std::string lastError() const { return ql_client_last_error(client_.get()); }

    // The handler runs on an SDK thread and must not call this client; post to your own thread instead.
    // Without a handler, events are queued for pollEvent.
    void onEvent(EventHandler handler)
    {
        if (!handler) {
            ql_set_event_callback(client_.get(), nullptr, nullptr);
            handler_.reset();
            return;
        }
        auto next = std::make_unique<EventHandler>(std::move(handler));
        ql_set_event_callback(client_.get(), &Client::dispatch, next.get());
        // Safe to release now: ql_set_event_callback waited for a running callback to return
        handler_ = std::move(next);
    }

    // Win32 event HANDLE, signaled while queued events are waiting
    void* eventHandle() const noexcept { return ql_event_handle(client_.get()); }

    std::optional<Event> pollEvent()
    {
        ql_event e;
        if (!ql_poll_event(client_.get(), &e))
            return std::nullopt;
        return Event{ static_cast<EventType>(e.type), static_cast<CloseReason>(e.reason) };
    }

    ql_client* native() const noexcept { return client_.get(); }

private:
    using PathFn = ql_status(QL_CALL*)(ql_client*, const char*, std::uint32_t, ql_result*);
    using WidePathFn = ql_status(QL_CALL*)(ql_client*, const wchar_t*, std::uint32_t, ql_result*);
    using Fn = ql_status(QL_CALL*)(ql_client*, std::uint32_t, ql_result*);

    struct Closer {
        void operator()(ql_client* client) const noexcept { ql_client_close(client); }
    };

    static void QL_CALL dispatch(const ql_event* e, void* user)
    {
        try {
            (*static_cast<EventHandler*>(user))(Event{ static_cast<EventType>(e->type), static_cast<CloseReason>(e->reason) });
        } catch (...) {
            // Exceptions must not cross into the C library
        }
    }

    static Expected<Result> check(ql_status status, ql_result result)
    {
        if (status != QL_OK)
            return static_cast<Status>(status);
        return static_cast<Result>(result);
    }

    Expected<Result> pathCall(PathFn fn, WidePathFn wideFn, const std::filesystem::path& path, const PreviewOptions& options)
    {
        ql_result result = QL_RESULT_NONE;
#ifdef _WIN32
        (void)fn;
        auto status = wideFn(client_.get(), path.c_str(), options.flags(), &result);
#else
        (void)wideFn;
        auto status = fn(client_.get(), detail::toUtf8(path).c_str(), options.flags(), &result);
#endif
        return check(status, result);
    }

    Expected<Result> call(Fn fn, const PreviewOptions& options)
    {
        ql_result result = QL_RESULT_NONE;
        auto status = fn(client_.get(), options.flags(), &result);
        return check(status, result);
    }

    // Declared first so that it is destroyed after client_, whose thread may be calling it
    std::unique_ptr<EventHandler> handler_;
    std::unique_ptr<ql_client, Closer> client_;
};

// Whether QuickLook is running, any version
inline bool isRunning() noexcept
{
    return ql_is_running() != 0;
}

// Starts QuickLook and previews path. Only call this when the user asked for it.
inline Status launch(const std::filesystem::path& path)
{
#ifdef _WIN32
    return static_cast<Status>(ql_launch_w(path.c_str()));
#else
    return static_cast<Status>(ql_launch(detail::toUtf8(path).c_str()));
#endif
}

// Toggles the preview of path without a client and without waiting for the result
inline Status toggleOnce(const std::filesystem::path& path)
{
#ifdef _WIN32
    return static_cast<Status>(ql_toggle_once_w(path.c_str()));
#else
    return static_cast<Status>(ql_toggle_once(detail::toUtf8(path).c_str()));
#endif
}

} // namespace ql

/*
 * quicklook.h - QuickLook SDK for C, interop protocol 2
 * https://github.com/QL-Win/QuickLook/blob/master/sdk/protocol/PROTOCOL.md
 *
 * SPDX-License-Identifier: 0BSD
 *
 * Single-header library. In exactly one C or C++ source file write
 *
 *     #define QUICKLOOK_IMPLEMENTATION
 *     #include "quicklook.h"
 *
 * To build a DLL, also define QUICKLOOK_SHARED and QUICKLOOK_BUILD in that file.
 * Code using the DLL defines QUICKLOOK_SHARED only.
 *
 * Strings are UTF-8 unless a function name ends in _w. Every function is thread-safe.
 * On platforms other than Windows the library compiles, and every call reports QL_E_UNSUPPORTED.
 */

#ifndef QUICKLOOK_H
#define QUICKLOOK_H

#include <stddef.h>
#include <stdint.h>
#include <wchar.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(QUICKLOOK_SHARED) && defined(_WIN32)
#  if defined(QUICKLOOK_BUILD)
#    define QL_API __declspec(dllexport)
#  else
#    define QL_API __declspec(dllimport)
#  endif
#else
#  define QL_API
#endif

#if defined(_WIN32)
#  define QL_CALL __cdecl
#else
#  define QL_CALL
#endif

#define QL_SDK_VERSION_MAJOR 1
#define QL_SDK_VERSION_MINOR 0
#define QL_SDK_VERSION_PATCH 0
#define QL_PROTOCOL_VERSION 2

typedef struct ql_client ql_client;

typedef enum ql_status {
    QL_OK = 0,

    /* Client-side conditions */
    QL_E_NOT_RUNNING = 1,   /* QuickLook is not running */
    QL_E_BUSY = 2,          /* the pipe stayed busy for the whole timeout */
    QL_E_TIMEOUT = 3,       /* no response in time */
    QL_E_DISCONNECTED = 4,  /* QuickLook closed the connection; the next call reconnects */
    QL_E_UNSUPPORTED = 5,   /* not available with this QuickLook version or platform */
    QL_E_NOT_INSTALLED = 6, /* ql_launch found no usable QuickLook.exe */

    /* Errors reported by QuickLook */
    QL_E_INVALID_REQUEST = 7,
    QL_E_UNKNOWN_OP = 8,
    QL_E_INVALID_ARG = 9,   /* also returned for invalid arguments to this library */
    QL_E_NOT_FOUND = 10,
    QL_E_FILTERED = 11,
    QL_E_INTERNAL = 12,

    /* Failures inside this library */
    QL_E_PROTOCOL = 13,     /* malformed message from QuickLook */
    QL_E_IO = 14,
    QL_E_NO_MEMORY = 15
} ql_status;

typedef enum ql_result {
    QL_RESULT_NONE = 0,
    QL_RESULT_SENT = 1,       /* delivered without waiting (QL_PREVIEW_NO_WAIT or an older QuickLook) */
    QL_RESULT_OPENED = 2,
    QL_RESULT_CLOSED = 3,
    QL_RESULT_UNCHANGED = 4,
    QL_RESULT_IGNORED = 5,    /* nothing to do, e.g. switch while no preview is open */
    QL_RESULT_SUPERSEDED = 6, /* skipped because a newer show request followed */
    QL_RESULT_DONE = 7
} ql_result;

/* Flags for the ql_preview_* functions */
#define QL_PREVIEW_TOPMOST 0x1u /* toggle and open: keep the window above other windows */
#define QL_PREVIEW_PIN     0x2u /* toggle and open: detach the window right after opening */
#define QL_PREVIEW_NO_WAIT 0x4u /* send without waiting for the result; the result is QL_RESULT_SENT */

/* Flags for ql_client_options */
#define QL_CLIENT_KEYBOARD_HOST   0x1u /* this process handles its own keys; see PROTOCOL.md section 8 */
#define QL_CLIENT_NO_V1_FALLBACK  0x2u /* report QL_E_NOT_RUNNING instead of using the v1 pipe */

typedef struct ql_client_options {
    uint32_t    struct_size; /* sizeof(ql_client_options) */
    const char* app_name;    /* optional, shown in QuickLook's logs */
    const char* app_version; /* optional */
    uint32_t    flags;       /* QL_CLIENT_* */
    uint32_t    timeout_ms;  /* connect and response timeout, 0 = 3000 */
} ql_client_options;

typedef enum ql_event_type {
    QL_EVENT_CONNECTED = 1,      /* connected to QuickLook */
    QL_EVENT_DISCONNECTED = 2,   /* connection lost, e.g. QuickLook exited; any preview is gone */
    QL_EVENT_PREVIEW_CLOSED = 3  /* this client no longer owns the preview, see reason */
} ql_event_type;

typedef enum ql_close_reason {
    QL_CLOSE_NONE = 0,
    QL_CLOSE_CLOSED = 1,   /* the window was closed */
    QL_CLOSE_REPLACED = 2, /* another source now shows a different file */
    QL_CLOSE_DETACHED = 3  /* the window was pinned and is no longer controlled */
} ql_close_reason;

typedef struct ql_event {
    ql_event_type   type;
    ql_close_reason reason; /* QL_EVENT_PREVIEW_CLOSED only */
} ql_event;

typedef struct ql_state {
    uint32_t struct_size; /* sizeof(ql_state) */
    int      visible;
    int      owned;       /* this client owns the preview */
    char*    path;        /* UTF-8, NULL when not visible; release with ql_state_free */
} ql_state;

typedef struct ql_server_info {
    uint32_t struct_size; /* sizeof(ql_server_info) */
    int      protocol;    /* 2, or 1 when only the v1 pipe is available */
    uint32_t pid;         /* 0 with protocol 1 */
    char     version[32]; /* QuickLook version, empty with protocol 1 */
} ql_server_info;

/* Runs on an SDK thread. Do not call functions of the same client from here; post to your own thread instead. */
typedef void (QL_CALL *ql_event_callback)(const ql_event* event, void* user_data);

/* (major << 16) | (minor << 8) | patch */
QL_API uint32_t    QL_CALL ql_sdk_version(void);
QL_API const char* QL_CALL ql_status_string(ql_status status); /* "not_found", ... */
QL_API const char* QL_CALL ql_result_string(ql_result result); /* "opened", ... */

/*
 * Creates a client. QuickLook does not have to be running: the client connects on the first call
 * and reconnects after QuickLook restarts. With QL_CLIENT_KEYBOARD_HOST it also keeps reconnecting
 * in the background so that QuickLook knows about this process as soon as it starts.
 * options may be NULL.
 */
QL_API ql_status QL_CALL ql_client_open(const ql_client_options* options, ql_client** client);
QL_API void      QL_CALL ql_client_close(ql_client* client);

/* Connects now. QL_E_UNSUPPORTED means only an older QuickLook is running; the ql_preview_* calls still work. */
QL_API ql_status QL_CALL ql_connect(ql_client* client);

/* Message QuickLook sent with the last error of this client, or "". Valid until the next call. */
QL_API const char* QL_CALL ql_client_last_error(ql_client* client);

/*
 * Preview requests, see PROTOCOL.md section 5. result may be NULL.
 * While QuickLook is not running, switch, close, reload, fullscreen and pin succeed with QL_RESULT_IGNORED.
 */
QL_API ql_status QL_CALL ql_preview_toggle(ql_client* client, const char* path, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_open(ql_client* client, const char* path, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_switch(ql_client* client, const char* path, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_toggle_w(ql_client* client, const wchar_t* path, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_open_w(ql_client* client, const wchar_t* path, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_switch_w(ql_client* client, const wchar_t* path, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_close(ql_client* client, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_reload(ql_client* client, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_fullscreen(ql_client* client, uint32_t flags, ql_result* result);
QL_API ql_status QL_CALL ql_preview_pin(ql_client* client, uint32_t flags, ql_result* result);

/* Set out->struct_size first. QL_E_UNSUPPORTED with an older QuickLook. */
QL_API ql_status QL_CALL ql_get_state(ql_client* client, ql_state* out);
QL_API void      QL_CALL ql_state_free(ql_state* state);
QL_API ql_status QL_CALL ql_get_server_info(ql_client* client, ql_server_info* out);

/*
 * Events are delivered either to the callback or, while no callback is set, to a queue of the
 * 64 most recent events. ql_set_event_callback waits for a running callback to return, so the
 * previous user_data can be released afterwards.
 */
QL_API void  QL_CALL ql_set_event_callback(ql_client* client, ql_event_callback callback, void* user_data);
QL_API void* QL_CALL ql_event_handle(ql_client* client); /* Win32 event HANDLE, signaled while the queue is not empty */
QL_API int   QL_CALL ql_poll_event(ql_client* client, ql_event* out); /* 1 if an event was dequeued */

/* Whether QuickLook is running, any version */
QL_API int QL_CALL ql_is_running(void);

/*
 * Starts QuickLook and previews path, as described in PROTOCOL.md section 11.
 * Only call this when the user asked for it; QL_E_NOT_INSTALLED if no QuickLook.exe is registered.
 */
QL_API ql_status QL_CALL ql_launch(const char* path);
QL_API ql_status QL_CALL ql_launch_w(const wchar_t* path);

/* Toggles the preview of path without creating a client and without waiting for the result */
QL_API ql_status QL_CALL ql_toggle_once(const char* path);
QL_API ql_status QL_CALL ql_toggle_once_w(const wchar_t* path);

#ifdef __cplusplus
}
#endif

#endif /* QUICKLOOK_H */

/* ------------------------------------------------------------------------------------------------ */

#if defined(QUICKLOOK_IMPLEMENTATION) && !defined(QUICKLOOK_IMPLEMENTATION_DONE)
#define QUICKLOOK_IMPLEMENTATION_DONE

#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#include <sddl.h>
#ifdef _MSC_VER
#pragma comment(lib, "advapi32.lib")
#endif
#endif

#ifdef __cplusplus
extern "C" {
#endif

QL_API uint32_t QL_CALL ql_sdk_version(void)
{
    return ((uint32_t)QL_SDK_VERSION_MAJOR << 16) | ((uint32_t)QL_SDK_VERSION_MINOR << 8) | QL_SDK_VERSION_PATCH;
}

QL_API const char* QL_CALL ql_status_string(ql_status status)
{
    switch (status) {
    case QL_OK: return "ok";
    case QL_E_NOT_RUNNING: return "not_running";
    case QL_E_BUSY: return "busy";
    case QL_E_TIMEOUT: return "timeout";
    case QL_E_DISCONNECTED: return "disconnected";
    case QL_E_UNSUPPORTED: return "unsupported";
    case QL_E_NOT_INSTALLED: return "not_installed";
    case QL_E_INVALID_REQUEST: return "invalid_request";
    case QL_E_UNKNOWN_OP: return "unknown_op";
    case QL_E_INVALID_ARG: return "invalid_arg";
    case QL_E_NOT_FOUND: return "not_found";
    case QL_E_FILTERED: return "filtered";
    case QL_E_INTERNAL: return "internal";
    case QL_E_PROTOCOL: return "protocol";
    case QL_E_IO: return "io";
    case QL_E_NO_MEMORY: return "no_memory";
    }
    return "unknown";
}

QL_API const char* QL_CALL ql_result_string(ql_result result)
{
    switch (result) {
    case QL_RESULT_NONE: return "none";
    case QL_RESULT_SENT: return "sent";
    case QL_RESULT_OPENED: return "opened";
    case QL_RESULT_CLOSED: return "closed";
    case QL_RESULT_UNCHANGED: return "unchanged";
    case QL_RESULT_IGNORED: return "ignored";
    case QL_RESULT_SUPERSEDED: return "superseded";
    case QL_RESULT_DONE: return "done";
    }
    return "unknown";
}

QL_API void QL_CALL ql_state_free(ql_state* state)
{
    if (state) {
        free(state->path);
        state->path = NULL;
    }
}

#ifdef _WIN32

#define QL__DEFAULT_TIMEOUT 3000
#define QL__RECONNECT_INTERVAL 2000
#define QL__MAX_MESSAGE (1024 * 1024)
#define QL__EVENT_QUEUE 64
#define QL__MAX_TOKENS 256
#define QL__PIPE_NAME 192

#define QL__HAS_FIELD(p, type, field) \
    ((p)->struct_size >= offsetof(type, field) + sizeof(((type*)0)->field))

/* ---- strings ---------------------------------------------------------------------------------- */

typedef struct ql__sb {
    char*  p;
    size_t len;
    size_t cap;
    int    failed;
} ql__sb;

static void ql__sb_add(ql__sb* b, const char* s, size_t n)
{
    if (b->failed)
        return;
    if (b->len + n + 1 > b->cap) {
        size_t cap = b->cap ? b->cap : 256;
        char* p;
        while (cap < b->len + n + 1)
            cap *= 2;
        p = (char*)realloc(b->p, cap);
        if (!p) {
            b->failed = 1;
            return;
        }
        b->p = p;
        b->cap = cap;
    }
    memcpy(b->p + b->len, s, n);
    b->len += n;
    b->p[b->len] = '\0';
}

static void ql__sb_str(ql__sb* b, const char* s)
{
    ql__sb_add(b, s, strlen(s));
}

static void ql__sb_uint(ql__sb* b, unsigned long long v)
{
    char t[24];
    int i = (int)sizeof t;
    do {
        t[--i] = (char)('0' + v % 10);
        v /= 10;
    } while (v);
    ql__sb_add(b, t + i, sizeof t - (size_t)i);
}

static void ql__sb_json(ql__sb* b, const char* s)
{
    static const char hex[] = "0123456789abcdef";
    ql__sb_add(b, "\"", 1);
    for (; *s; s++) {
        unsigned char ch = (unsigned char)*s;
        switch (ch) {
        case '"': ql__sb_add(b, "\\\"", 2); break;
        case '\\': ql__sb_add(b, "\\\\", 2); break;
        case '\n': ql__sb_add(b, "\\n", 2); break;
        case '\r': ql__sb_add(b, "\\r", 2); break;
        case '\t': ql__sb_add(b, "\\t", 2); break;
        default:
            if (ch < 0x20) {
                char e[6];
                e[0] = '\\'; e[1] = 'u'; e[2] = '0'; e[3] = '0';
                e[4] = hex[ch >> 4]; e[5] = hex[ch & 15];
                ql__sb_add(b, e, 6);
            } else {
                ql__sb_add(b, s, 1);
            }
        }
    }
    ql__sb_add(b, "\"", 1);
}

static char* ql__strdup(const char* s)
{
    size_t n;
    char* d;
    if (!s)
        return NULL;
    n = strlen(s) + 1;
    d = (char*)malloc(n);
    if (d)
        memcpy(d, s, n);
    return d;
}

static void ql__copy(char* dst, size_t cap, const char* src)
{
    size_t n = strlen(src);
    if (n >= cap)
        n = cap - 1;
    memcpy(dst, src, n);
    dst[n] = '\0';
}

static char* ql__utf8(const wchar_t* w)
{
    int n = WideCharToMultiByte(CP_UTF8, 0, w, -1, NULL, 0, NULL, NULL);
    char* s;
    if (n <= 0)
        return NULL;
    s = (char*)malloc((size_t)n);
    if (s && WideCharToMultiByte(CP_UTF8, 0, w, -1, s, n, NULL, NULL) <= 0) {
        free(s);
        return NULL;
    }
    return s;
}

static wchar_t* ql__wide(const char* s)
{
    int n = MultiByteToWideChar(CP_UTF8, 0, s, -1, NULL, 0);
    wchar_t* w;
    if (n <= 0)
        return NULL;
    w = (wchar_t*)malloc((size_t)n * sizeof(wchar_t));
    if (w && MultiByteToWideChar(CP_UTF8, 0, s, -1, w, n) <= 0) {
        free(w);
        return NULL;
    }
    return w;
}

/* ---- JSON ------------------------------------------------------------------------------------- */

enum { QL__J_OBJECT = 1, QL__J_ARRAY, QL__J_STRING, QL__J_NUMBER, QL__J_TRUE, QL__J_FALSE, QL__J_NULL };

/* Tokens in document order; size counts members of an object or elements of an array */
typedef struct ql__tok {
    int type;
    int start;
    int end;
    int size;
} ql__tok;

typedef struct ql__parser {
    const char* s;
    int n;
    int pos;
    ql__tok* toks;
    int count;
    int cap;
} ql__parser;

static int ql__hex(char c)
{
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

static int ql__jnew(ql__parser* p, int type, int start)
{
    ql__tok* t;
    if (p->count >= p->cap)
        return -1;
    t = &p->toks[p->count];
    t->type = type;
    t->start = start;
    t->end = start;
    t->size = 0;
    return p->count++;
}

static void ql__jws(ql__parser* p)
{
    while (p->pos < p->n) {
        char c = p->s[p->pos];
        if (c != ' ' && c != '\t' && c != '\r' && c != '\n')
            break;
        p->pos++;
    }
}

static int ql__jstring(ql__parser* p)
{
    int start = ++p->pos;
    while (p->pos < p->n) {
        unsigned char c = (unsigned char)p->s[p->pos];
        if (c == '"') {
            int i = ql__jnew(p, QL__J_STRING, start);
            if (i < 0)
                return -1;
            p->toks[i].end = p->pos++;
            return i;
        }
        if (c < 0x20)
            return -1;
        if (c == '\\') {
            if (++p->pos >= p->n)
                return -1;
            c = (unsigned char)p->s[p->pos];
            if (c == 'u') {
                int k;
                for (k = 1; k <= 4; k++)
                    if (p->pos + k >= p->n || ql__hex(p->s[p->pos + k]) < 0)
                        return -1;
                p->pos += 4;
            } else if (c == 0 || !strchr("\"\\/bfnrt", c)) {
                return -1;
            }
        }
        p->pos++;
    }
    return -1;
}

static int ql__jvalue(ql__parser* p, int depth)
{
    int i;
    char c;
    if (depth > 32)
        return -1;
    ql__jws(p);
    if (p->pos >= p->n)
        return -1;
    c = p->s[p->pos];
    if (c == '{' || c == '[') {
        int is_object = c == '{';
        char close = is_object ? '}' : ']';
        i = ql__jnew(p, is_object ? QL__J_OBJECT : QL__J_ARRAY, p->pos);
        if (i < 0)
            return -1;
        p->pos++;
        ql__jws(p);
        if (p->pos < p->n && p->s[p->pos] == close) {
            p->toks[i].end = ++p->pos;
            return i;
        }
        for (;;) {
            if (is_object) {
                ql__jws(p);
                if (p->pos >= p->n || p->s[p->pos] != '"' || ql__jstring(p) < 0)
                    return -1;
                ql__jws(p);
                if (p->pos >= p->n || p->s[p->pos] != ':')
                    return -1;
                p->pos++;
            }
            if (ql__jvalue(p, depth + 1) < 0)
                return -1;
            p->toks[i].size++;
            ql__jws(p);
            if (p->pos >= p->n)
                return -1;
            if (p->s[p->pos] == ',') {
                p->pos++;
                continue;
            }
            if (p->s[p->pos] == close) {
                p->toks[i].end = ++p->pos;
                return i;
            }
            return -1;
        }
    }
    if (c == '"')
        return ql__jstring(p);
    {
        int start = p->pos, len, type, k;
        while (p->pos < p->n && !strchr(",]} \t\r\n", p->s[p->pos]))
            p->pos++;
        len = p->pos - start;
        if (len == 4 && !memcmp(p->s + start, "true", 4)) {
            type = QL__J_TRUE;
        } else if (len == 5 && !memcmp(p->s + start, "false", 5)) {
            type = QL__J_FALSE;
        } else if (len == 4 && !memcmp(p->s + start, "null", 4)) {
            type = QL__J_NULL;
        } else {
            if (len == 0 || !(c == '-' || (c >= '0' && c <= '9')))
                return -1;
            for (k = start; k < p->pos; k++)
                if (!strchr("0123456789+-.eE", p->s[k]))
                    return -1;
            type = QL__J_NUMBER;
        }
        i = ql__jnew(p, type, start);
        if (i < 0)
            return -1;
        p->toks[i].end = p->pos;
        return i;
    }
}

/* Returns the number of tokens, or -1 if s is not a single JSON value */
static int ql__jparse(const char* s, size_t n, ql__tok* toks, int cap)
{
    ql__parser p;
    if (n > QL__MAX_MESSAGE)
        return -1;
    p.s = s;
    p.n = (int)n;
    p.pos = 0;
    p.toks = toks;
    p.count = 0;
    p.cap = cap;
    if (ql__jvalue(&p, 0) != 0)
        return -1;
    ql__jws(&p);
    return p.pos == p.n ? p.count : -1;
}

static int ql__jskip(const ql__tok* t, int i)
{
    int k, n = t[i].size;
    if (t[i].type == QL__J_OBJECT) {
        for (i++, k = 0; k < n; k++)
            i = ql__jskip(t, i + 1);
        return i;
    }
    if (t[i].type == QL__J_ARRAY) {
        for (i++, k = 0; k < n; k++)
            i = ql__jskip(t, i);
        return i;
    }
    return i + 1;
}

/* Index of the value of key in object obj, or -1 */
static int ql__jget(const char* s, const ql__tok* t, int obj, const char* key)
{
    int k, i;
    size_t len = strlen(key);
    if (obj < 0 || t[obj].type != QL__J_OBJECT)
        return -1;
    for (i = obj + 1, k = 0; k < t[obj].size; k++) {
        if ((size_t)(t[i].end - t[i].start) == len && !memcmp(s + t[i].start, key, len))
            return i + 1;
        i = ql__jskip(t, i + 1);
    }
    return -1;
}

static int ql__jeq(const char* s, const ql__tok* t, int i, const char* literal)
{
    size_t len = strlen(literal);
    return i >= 0 && t[i].type == QL__J_STRING && (size_t)(t[i].end - t[i].start) == len
        && !memcmp(s + t[i].start, literal, len);
}

static long long ql__jint(const char* s, const ql__tok* t, int i)
{
    long long v = 0;
    int k, negative;
    if (i < 0 || t[i].type != QL__J_NUMBER)
        return 0;
    k = t[i].start;
    negative = s[k] == '-';
    if (negative)
        k++;
    for (; k < t[i].end && s[k] >= '0' && s[k] <= '9'; k++)
        v = v * 10 + (s[k] - '0');
    return negative ? -v : v;
}

static size_t ql__utf8_put(unsigned cp, char* o)
{
    if (cp < 0x80) {
        o[0] = (char)cp;
        return 1;
    }
    if (cp < 0x800) {
        o[0] = (char)(0xC0 | (cp >> 6));
        o[1] = (char)(0x80 | (cp & 0x3F));
        return 2;
    }
    if (cp < 0x10000) {
        o[0] = (char)(0xE0 | (cp >> 12));
        o[1] = (char)(0x80 | ((cp >> 6) & 0x3F));
        o[2] = (char)(0x80 | (cp & 0x3F));
        return 3;
    }
    o[0] = (char)(0xF0 | (cp >> 18));
    o[1] = (char)(0x80 | ((cp >> 12) & 0x3F));
    o[2] = (char)(0x80 | ((cp >> 6) & 0x3F));
    o[3] = (char)(0x80 | (cp & 0x3F));
    return 4;
}

static unsigned ql__hex4(const char* p)
{
    return (unsigned)(ql__hex(p[0]) << 12 | ql__hex(p[1]) << 8 | ql__hex(p[2]) << 4 | ql__hex(p[3]));
}

/* Unescaped copy of string token i, or NULL */
static char* ql__jstrdup(const char* s, const ql__tok* t, int i)
{
    const char* p;
    const char* end;
    char* out;
    char* o;
    if (i < 0 || t[i].type != QL__J_STRING)
        return NULL;
    p = s + t[i].start;
    end = s + t[i].end;
    /* An escape sequence is never shorter than its UTF-8 encoding */
    out = o = (char*)malloc((size_t)(end - p) + 1);
    if (!out)
        return NULL;
    while (p < end) {
        if (*p != '\\') {
            *o++ = *p++;
            continue;
        }
        p++;
        switch (*p++) {
        case 'b': *o++ = '\b'; break;
        case 'f': *o++ = '\f'; break;
        case 'n': *o++ = '\n'; break;
        case 'r': *o++ = '\r'; break;
        case 't': *o++ = '\t'; break;
        case 'u': {
            unsigned cp = ql__hex4(p);
            p += 4;
            if (cp >= 0xD800 && cp <= 0xDBFF && end - p >= 6 && p[0] == '\\' && p[1] == 'u') {
                unsigned low = ql__hex4(p + 2);
                if (low >= 0xDC00 && low <= 0xDFFF) {
                    cp = 0x10000 + ((cp - 0xD800) << 10) + (low - 0xDC00);
                    p += 6;
                }
            }
            if (cp >= 0xD800 && cp <= 0xDFFF)
                cp = 0xFFFD;
            o += ql__utf8_put(cp, o);
            break;
        }
        default: *o++ = p[-1]; break;
        }
    }
    *o = '\0';
    return out;
}

/* ---- pipes ------------------------------------------------------------------------------------ */

static void ql__wcat(wchar_t* dst, size_t cap, const wchar_t* a, const wchar_t* b)
{
    size_t na = wcslen(a), nb = wcslen(b);
    if (na + nb >= cap) {
        dst[0] = L'\0';
        return;
    }
    memcpy(dst, a, na * sizeof(wchar_t));
    memcpy(dst + na, b, (nb + 1) * sizeof(wchar_t));
}

static int ql__pipe_names(wchar_t* v2, wchar_t* v1)
{
    HANDLE token = NULL;
    DWORD len = 0;
    TOKEN_USER* user;
    LPWSTR sid = NULL;
    int ok = 0;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token))
        return 0;
    GetTokenInformation(token, TokenUser, NULL, 0, &len);
    user = (TOKEN_USER*)malloc(len ? len : 1);
    if (user && GetTokenInformation(token, TokenUser, user, len, &len)
        && ConvertSidToStringSidW(user->User.Sid, &sid)) {
        ql__wcat(v2, QL__PIPE_NAME, L"\\\\.\\pipe\\QuickLook.App.Pipe.v2.", sid);
        ql__wcat(v1, QL__PIPE_NAME, L"\\\\.\\pipe\\QuickLook.App.Pipe.", sid);
        ok = v2[0] && v1[0];
        LocalFree(sid);
    }
    free(user);
    CloseHandle(token);
    return ok;
}

/* Checks for the pipe without connecting to it */
static int ql__pipe_exists(const wchar_t* name)
{
    return WaitNamedPipeW(name, 1) || GetLastError() == ERROR_SEM_TIMEOUT;
}

static DWORD ql__remaining(DWORD start, DWORD timeout)
{
    DWORD elapsed = GetTickCount() - start;
    return elapsed >= timeout ? 0 : timeout - elapsed;
}

/* Opens a pipe, waiting while it is busy. Returns QL_E_NOT_RUNNING if it does not exist. */
static ql_status ql__open_pipe(const wchar_t* name, DWORD access, DWORD flags, DWORD timeout, HANDLE* out)
{
    DWORD start = GetTickCount();
    for (;;) {
        DWORD err, remaining;
        HANDLE h = CreateFileW(name, access, 0, NULL, OPEN_EXISTING, flags, NULL);
        if (h != INVALID_HANDLE_VALUE) {
            *out = h;
            return QL_OK;
        }
        err = GetLastError();
        if (err == ERROR_FILE_NOT_FOUND)
            return QL_E_NOT_RUNNING;
        if (err != ERROR_PIPE_BUSY)
            return QL_E_IO;
        remaining = ql__remaining(start, timeout);
        if (remaining == 0)
            return QL_E_BUSY;
        WaitNamedPipeW(name, remaining);
    }
}

/* 1 = data, 0 = closed, failed or aborted, -1 = timeout */
static int ql__read(HANDLE pipe, HANDLE event, HANDLE abort, char* buf, DWORD cap, DWORD* got, DWORD timeout)
{
    OVERLAPPED ov;
    memset(&ov, 0, sizeof ov);
    ov.hEvent = event;
    *got = 0;
    if (!ReadFile(pipe, buf, cap, NULL, &ov)) {
        DWORD wait;
        HANDLE handles[2];
        if (GetLastError() != ERROR_IO_PENDING)
            return 0;
        handles[0] = event;
        handles[1] = abort;
        wait = WaitForMultipleObjects(abort ? 2 : 1, handles, FALSE, timeout);
        if (wait != WAIT_OBJECT_0) {
            CancelIoEx(pipe, &ov);
            if (GetOverlappedResult(pipe, &ov, got, TRUE) && *got > 0)
                return 1;
            return wait == WAIT_TIMEOUT ? -1 : 0;
        }
    }
    if (!GetOverlappedResult(pipe, &ov, got, FALSE))
        return 0;
    return *got > 0 ? 1 : 0;
}

static int ql__write(HANDLE pipe, HANDLE event, const char* data, size_t len, DWORD timeout)
{
    while (len > 0) {
        OVERLAPPED ov;
        DWORD n = 0;
        memset(&ov, 0, sizeof ov);
        ov.hEvent = event;
        if (!WriteFile(pipe, data, (DWORD)len, NULL, &ov)) {
            if (GetLastError() != ERROR_IO_PENDING)
                return 0;
            if (WaitForSingleObject(event, timeout) != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &ov);
                GetOverlappedResult(pipe, &ov, &n, TRUE);
                return 0;
            }
        }
        if (!GetOverlappedResult(pipe, &ov, &n, FALSE) || n == 0)
            return 0;
        data += n;
        len -= n;
    }
    return 1;
}

/* One line on the v1 pipe: connect, write, close */
static ql_status ql__v1_send(const wchar_t* name, const char* message, const char* path, const char* options, DWORD timeout)
{
    ql__sb b;
    HANDLE h;
    DWORD written = 0;
    ql_status st;
    memset(&b, 0, sizeof b);
    /* Build the line first: an older QuickLook stops listening if a client connects without writing one */
    ql__sb_str(&b, "QuickLook.App.PipeMessages.");
    ql__sb_str(&b, message);
    ql__sb_str(&b, "|");
    ql__sb_str(&b, path);
    ql__sb_str(&b, "|");
    ql__sb_str(&b, options);
    ql__sb_str(&b, "\n");
    if (b.failed) {
        free(b.p);
        return QL_E_NO_MEMORY;
    }
    st = ql__open_pipe(name, GENERIC_WRITE, 0, timeout, &h);
    if (st == QL_OK) {
        if (!WriteFile(h, b.p, (DWORD)b.len, &written, NULL) || written != b.len)
            st = QL_E_IO;
        CloseHandle(h);
    }
    free(b.p);
    return st;
}

/* ---- client ----------------------------------------------------------------------------------- */

typedef enum ql__op {
    QL__OP_TOGGLE,
    QL__OP_OPEN,
    QL__OP_SWITCH,
    QL__OP_CLOSE,
    QL__OP_RELOAD,
    QL__OP_FULLSCREEN,
    QL__OP_PIN,
    QL__OP_STATE
} ql__op;

static const char* const ql__op_names[] = {
    "preview.toggle", "preview.open", "preview.switch", "preview.close",
    "preview.reload", "preview.fullscreen", "preview.pin", "state.get",
};

static const char* const ql__v1_messages[] = {
    "Toggle", "Invoke", "Switch", "Close", "Reload", "Fullscreen", "Forget",
};

struct ql_client {
    char*    app_name;
    char*    app_version;
    uint32_t flags;
    DWORD    timeout;
    wchar_t  pipe_v2[QL__PIPE_NAME];
    wchar_t  pipe_v1[QL__PIPE_NAME];

    /* Serializes calls. Only its holder replaces pipe. */
    CRITICAL_SECTION call_lock;
    HANDLE   pipe;
    HANDLE   call_event;
    unsigned long long next_id;
    char     last_error[256];

    /* Guards everything below except the read buffer */
    CRITICAL_SECTION state_lock;
    CONDITION_VARIABLE state_cv;
    int      broken;  /* set by the SDK thread when the connection failed; the next call closes the pipe */
    int      closing;
    int      free_on_exit;
    unsigned long long waiting_id;
    char*    response;
    int      server_protocol;
    uint32_t server_pid;
    char     server_version[32];
    ql_event_callback callback;
    void*    callback_user;
    int      dispatching;
    ql_event queue[QL__EVENT_QUEUE];
    unsigned queue_head;
    unsigned queue_count;

    /* Read buffer, used by the connecting call until the pipe is handed to the SDK thread */
    char*    rbuf;
    size_t   rlen;
    size_t   rcap;

    HANDLE   thread;
    DWORD    thread_id;
    HANDLE   wake_event;
    HANDLE   stop_event;
    HANDLE   read_event;
    HANDLE   queue_event;
};

static void ql__set_error(ql_client* c, const char* message)
{
    ql__copy(c->last_error, sizeof c->last_error, message);
}

static int ql__append(ql_client* c, const char* data, size_t n)
{
    if (c->rlen + n > c->rcap) {
        size_t cap = c->rcap ? c->rcap : 4096;
        char* p;
        while (cap < c->rlen + n)
            cap *= 2;
        p = (char*)realloc(c->rbuf, cap);
        if (!p)
            return 0;
        c->rbuf = p;
        c->rcap = cap;
    }
    memcpy(c->rbuf + c->rlen, data, n);
    c->rlen += n;
    return 1;
}

/* Next complete line at *pos, without the line break */
static int ql__next_line(ql_client* c, size_t* pos, const char** line, size_t* len)
{
    const char* nl;
    if (*pos >= c->rlen)
        return 0;
    nl = (const char*)memchr(c->rbuf + *pos, '\n', c->rlen - *pos);
    if (!nl)
        return 0;
    *line = c->rbuf + *pos;
    *len = (size_t)(nl - *line);
    if (*len > 0 && (*line)[*len - 1] == '\r')
        (*len)--;
    *pos = (size_t)(nl - c->rbuf) + 1;
    return 1;
}

static void ql__consume(ql_client* c, size_t pos)
{
    memmove(c->rbuf, c->rbuf + pos, c->rlen - pos);
    c->rlen -= pos;
}

static void ql__emit(ql_client* c, ql_event_type type, ql_close_reason reason)
{
    ql_event e;
    ql_event_callback callback;
    void* user;
    e.type = type;
    e.reason = reason;
    EnterCriticalSection(&c->state_lock);
    if (c->closing) {
        LeaveCriticalSection(&c->state_lock);
        return;
    }
    callback = c->callback;
    user = c->callback_user;
    if (callback) {
        c->dispatching = 1;
    } else {
        if (c->queue_count == QL__EVENT_QUEUE) {
            c->queue_head = (c->queue_head + 1) % QL__EVENT_QUEUE;
            c->queue_count--;
        }
        c->queue[(c->queue_head + c->queue_count) % QL__EVENT_QUEUE] = e;
        c->queue_count++;
        SetEvent(c->queue_event);
    }
    LeaveCriticalSection(&c->state_lock);
    if (callback) {
        callback(&e, user);
        EnterCriticalSection(&c->state_lock);
        c->dispatching = 0;
        WakeAllConditionVariable(&c->state_cv);
        LeaveCriticalSection(&c->state_lock);
    }
}

static ql_status ql__error_status(ql_client* c, const char* s, const ql__tok* t)
{
    int error = ql__jget(s, t, 0, "error");
    int code = ql__jget(s, t, error, "code");
    char* message = ql__jstrdup(s, t, ql__jget(s, t, error, "message"));
    if (message) {
        ql__set_error(c, message);
        free(message);
    }
    if (ql__jeq(s, t, code, "invalid_request")) return QL_E_INVALID_REQUEST;
    if (ql__jeq(s, t, code, "unknown_op")) return QL_E_UNKNOWN_OP;
    if (ql__jeq(s, t, code, "invalid_arg")) return QL_E_INVALID_ARG;
    if (ql__jeq(s, t, code, "not_found")) return QL_E_NOT_FOUND;
    if (ql__jeq(s, t, code, "filtered")) return QL_E_FILTERED;
    return QL_E_INTERNAL;
}

/* QL_OK if the response says "ok": true, otherwise the reported error */
static ql_status ql__response_status(ql_client* c, const char* s, const ql__tok* t)
{
    int ok = ql__jget(s, t, 0, "ok");
    if (ok >= 0 && t[ok].type == QL__J_TRUE)
        return QL_OK;
    if (ok >= 0 && t[ok].type == QL__J_FALSE)
        return ql__error_status(c, s, t);
    ql__set_error(c, "Malformed response");
    return QL_E_PROTOCOL;
}

/* Sends hello on a new connection and reads its response. call_lock held. */
static ql_status ql__hello(ql_client* c, HANDLE pipe, DWORD start)
{
    ql__sb b;
    unsigned long long id = ++c->next_id;
    char chunk[4096];
    memset(&b, 0, sizeof b);
    ql__sb_str(&b, "{\"id\":");
    ql__sb_uint(&b, id);
    ql__sb_str(&b, ",\"op\":\"hello\",\"protocol\":2,\"client\":{\"name\":");
    ql__sb_json(&b, c->app_name ? c->app_name : "");
    ql__sb_str(&b, ",\"version\":");
    ql__sb_json(&b, c->app_version ? c->app_version : "");
    ql__sb_str(&b, "},\"keyboard\":");
    ql__sb_str(&b, (c->flags & QL_CLIENT_KEYBOARD_HOST) ? "\"host\"" : "\"quicklook\"");
    ql__sb_str(&b, ",\"events\":true}\n");
    if (b.failed) {
        free(b.p);
        return QL_E_NO_MEMORY;
    }
    if (!ql__write(pipe, c->call_event, b.p, b.len, ql__remaining(start, c->timeout))) {
        free(b.p);
        return QL_E_DISCONNECTED;
    }
    free(b.p);

    c->rlen = 0;
    for (;;) {
        size_t pos = 0, len;
        const char* line;
        DWORD got, remaining;
        int r;
        while (ql__next_line(c, &pos, &line, &len)) {
            ql__tok t[QL__MAX_TOKENS];
            ql_status st;
            int n = ql__jparse(line, len, t, QL__MAX_TOKENS);
            int server;
            if (n <= 0 || t[0].type != QL__J_OBJECT
                || (unsigned long long)ql__jint(line, t, ql__jget(line, t, 0, "id")) != id)
                continue;
            st = ql__response_status(c, line, t);
            if (st == QL_OK) {
                char* version;
                server = ql__jget(line, t, 0, "server");
                version = ql__jstrdup(line, t, ql__jget(line, t, server, "version"));
                EnterCriticalSection(&c->state_lock);
                c->server_protocol = (int)ql__jint(line, t, ql__jget(line, t, 0, "protocol"));
                c->server_pid = (uint32_t)ql__jint(line, t, ql__jget(line, t, server, "pid"));
                ql__copy(c->server_version, sizeof c->server_version, version ? version : "");
                LeaveCriticalSection(&c->state_lock);
                free(version);
            }
            ql__consume(c, pos);
            return st;
        }
        ql__consume(c, pos);
        if (c->rlen > QL__MAX_MESSAGE)
            return QL_E_PROTOCOL;
        remaining = ql__remaining(start, c->timeout);
        if (remaining == 0)
            return QL_E_TIMEOUT;
        r = ql__read(pipe, c->call_event, NULL, chunk, sizeof chunk, &got, remaining);
        if (r < 0)
            return QL_E_TIMEOUT;
        if (r == 0)
            return QL_E_DISCONNECTED;
        if (!ql__append(c, chunk, got))
            return QL_E_NO_MEMORY;
    }
}

/* Makes sure there is a usable connection. call_lock held. */
static ql_status ql__ensure(ql_client* c)
{
    HANDLE stale = NULL, h;
    DWORD start;
    ql_status st;

    EnterCriticalSection(&c->state_lock);
    if (c->pipe != INVALID_HANDLE_VALUE && c->broken) {
        stale = c->pipe;
        c->pipe = INVALID_HANDLE_VALUE;
        c->broken = 0;
    }
    LeaveCriticalSection(&c->state_lock);
    if (stale)
        CloseHandle(stale);
    if (c->pipe != INVALID_HANDLE_VALUE)
        return QL_OK;

    start = GetTickCount();
    st = ql__open_pipe(c->pipe_v2, GENERIC_READ | GENERIC_WRITE, FILE_FLAG_OVERLAPPED, c->timeout, &h);
    if (st != QL_OK)
        return st;
    st = ql__hello(c, h, start);
    if (st != QL_OK) {
        CloseHandle(h);
        return st;
    }

    EnterCriticalSection(&c->state_lock);
    c->pipe = h;
    c->broken = 0;
    LeaveCriticalSection(&c->state_lock);
    SetEvent(c->wake_event);
    return QL_OK;
}

/* Sends one request. Without wait the request has no id and gets no response. call_lock held. */
static ql_status ql__request(ql_client* c, const ql__sb* body, int wait, char** response)
{
    ql__sb b;
    unsigned long long id = 0;
    DWORD start;
    ql_status st;
    memset(&b, 0, sizeof b);
    ql__sb_str(&b, "{");
    if (wait) {
        id = ++c->next_id;
        ql__sb_str(&b, "\"id\":");
        ql__sb_uint(&b, id);
        ql__sb_str(&b, ",");
    }
    ql__sb_add(&b, body->p, body->len);
    ql__sb_str(&b, "}\n");
    if (b.failed) {
        free(b.p);
        return QL_E_NO_MEMORY;
    }

    if (wait) {
        EnterCriticalSection(&c->state_lock);
        c->waiting_id = id;
        free(c->response);
        c->response = NULL;
        LeaveCriticalSection(&c->state_lock);
    }

    if (!ql__write(c->pipe, c->call_event, b.p, b.len, c->timeout)) {
        free(b.p);
        /* Let the SDK thread notice the broken connection */
        CancelIoEx(c->pipe, NULL);
        EnterCriticalSection(&c->state_lock);
        c->waiting_id = 0;
        LeaveCriticalSection(&c->state_lock);
        return QL_E_DISCONNECTED;
    }
    free(b.p);
    if (!wait)
        return QL_OK;

    start = GetTickCount();
    EnterCriticalSection(&c->state_lock);
    while (!c->response && !c->broken && !c->closing) {
        DWORD remaining = ql__remaining(start, c->timeout);
        if (remaining == 0)
            break;
        SleepConditionVariableCS(&c->state_cv, &c->state_lock, remaining);
    }
    if (c->response) {
        *response = c->response;
        c->response = NULL;
        st = QL_OK;
    } else {
        st = (c->broken || c->closing) ? QL_E_DISCONNECTED : QL_E_TIMEOUT;
    }
    c->waiting_id = 0;
    LeaveCriticalSection(&c->state_lock);
    return st;
}

static ql_result ql__result_value(const char* s, const ql__tok* t, int i)
{
    if (ql__jeq(s, t, i, "opened")) return QL_RESULT_OPENED;
    if (ql__jeq(s, t, i, "closed")) return QL_RESULT_CLOSED;
    if (ql__jeq(s, t, i, "unchanged")) return QL_RESULT_UNCHANGED;
    if (ql__jeq(s, t, i, "ignored")) return QL_RESULT_IGNORED;
    if (ql__jeq(s, t, i, "superseded")) return QL_RESULT_SUPERSEDED;
    return QL_RESULT_DONE;
}

/* Used while the v2 pipe does not exist. call_lock held. */
static ql_status ql__fallback(ql_client* c, ql__op op, const char* path, uint32_t flags, ql_result* result)
{
    const char* message;
    const char* options = "";
    ql_status st;
    if ((c->flags & QL_CLIENT_NO_V1_FALLBACK) || !ql__pipe_exists(c->pipe_v1)) {
        if (op >= QL__OP_SWITCH && op <= QL__OP_PIN) {
            /* No preview can be open */
            if (result)
                *result = QL_RESULT_IGNORED;
            return QL_OK;
        }
        ql__set_error(c, "QuickLook is not running");
        return QL_E_NOT_RUNNING;
    }
    if (op == QL__OP_STATE) {
        ql__set_error(c, "This QuickLook version does not report its state");
        return QL_E_UNSUPPORTED;
    }
    message = ql__v1_messages[op];
    if ((op == QL__OP_TOGGLE || op == QL__OP_OPEN) && (flags & (QL_PREVIEW_TOPMOST | QL_PREVIEW_PIN))) {
        /* v1 Toggle with options always opens */
        message = "Toggle";
        if ((flags & QL_PREVIEW_TOPMOST) && (flags & QL_PREVIEW_PIN))
            options = "/top,/pin";
        else
            options = (flags & QL_PREVIEW_TOPMOST) ? "/top" : "/pin";
    }
    st = ql__v1_send(c->pipe_v1, message, path ? path : "", options, c->timeout);
    if (st == QL_OK && result)
        *result = QL_RESULT_SENT;
    return st;
}

static ql_status ql__execute(ql_client* c, ql__op op, const char* path, uint32_t flags, ql_result* result, char** response_out)
{
    ql__sb body;
    char* response = NULL;
    ql_status st;
    int wait = !(flags & QL_PREVIEW_NO_WAIT) || response_out;

    if (result)
        *result = QL_RESULT_NONE;
    if (!c || (op <= QL__OP_SWITCH && (!path || !path[0])))
        return QL_E_INVALID_ARG;

    memset(&body, 0, sizeof body);
    ql__sb_str(&body, "\"op\":");
    ql__sb_json(&body, ql__op_names[op]);
    if (op <= QL__OP_SWITCH) {
        ql__sb_str(&body, ",\"path\":");
        ql__sb_json(&body, path);
    }
    if (op <= QL__OP_OPEN) {
        if (flags & QL_PREVIEW_TOPMOST)
            ql__sb_str(&body, ",\"topmost\":true");
        if (flags & QL_PREVIEW_PIN)
            ql__sb_str(&body, ",\"pin\":true");
    }
    if (body.failed) {
        free(body.p);
        return QL_E_NO_MEMORY;
    }

    EnterCriticalSection(&c->call_lock);
    c->last_error[0] = '\0';
    st = ql__ensure(c);
    if (st == QL_E_NOT_RUNNING) {
        st = ql__fallback(c, op, path, flags, result);
    } else if (st == QL_OK) {
        st = ql__request(c, &body, wait, &response);
        if (st == QL_OK && !wait) {
            if (result)
                *result = QL_RESULT_SENT;
        } else if (st == QL_OK) {
            ql__tok t[QL__MAX_TOKENS];
            int n = ql__jparse(response, strlen(response), t, QL__MAX_TOKENS);
            if (n <= 0 || t[0].type != QL__J_OBJECT) {
                ql__set_error(c, "Malformed response");
                st = QL_E_PROTOCOL;
            } else {
                st = ql__response_status(c, response, t);
                if (st == QL_OK && result)
                    *result = ql__result_value(response, t, ql__jget(response, t, 0, "result"));
            }
        }
    }
    LeaveCriticalSection(&c->call_lock);

    free(body.p);
    if (st == QL_OK && response_out)
        *response_out = response;
    else
        free(response);
    return st;
}

static void ql__handle_line(ql_client* c, const char* line, size_t len)
{
    ql__tok t[QL__MAX_TOKENS];
    int n = ql__jparse(line, len, t, QL__MAX_TOKENS);
    int event, id;
    if (n <= 0 || t[0].type != QL__J_OBJECT)
        return;

    event = ql__jget(line, t, 0, "event");
    if (event >= 0) {
        if (ql__jeq(line, t, event, "preview.closed")) {
            int reason = ql__jget(line, t, 0, "reason");
            ql_close_reason r = QL_CLOSE_CLOSED;
            if (ql__jeq(line, t, reason, "replaced"))
                r = QL_CLOSE_REPLACED;
            else if (ql__jeq(line, t, reason, "detached"))
                r = QL_CLOSE_DETACHED;
            ql__emit(c, QL_EVENT_PREVIEW_CLOSED, r);
        }
        return;
    }

    id = ql__jget(line, t, 0, "id");
    if (id >= 0 && t[id].type == QL__J_NUMBER) {
        unsigned long long value = (unsigned long long)ql__jint(line, t, id);
        EnterCriticalSection(&c->state_lock);
        if (value != 0 && value == c->waiting_id && !c->response) {
            c->response = (char*)malloc(len + 1);
            if (c->response) {
                memcpy(c->response, line, len);
                c->response[len] = '\0';
            }
            WakeAllConditionVariable(&c->state_cv);
        }
        LeaveCriticalSection(&c->state_lock);
    }
}

static void ql__destroy(ql_client* c);

static DWORD WINAPI ql__thread_main(LPVOID arg)
{
    ql_client* c = (ql_client*)arg;
    char chunk[4096];
    int free_on_exit;

    for (;;) {
        HANDLE pipe;
        int usable;

        EnterCriticalSection(&c->state_lock);
        if (c->closing) {
            LeaveCriticalSection(&c->state_lock);
            break;
        }
        pipe = c->pipe;
        usable = pipe != INVALID_HANDLE_VALUE && !c->broken;
        LeaveCriticalSection(&c->state_lock);

        if (!usable) {
            int keyboard_host = (c->flags & QL_CLIENT_KEYBOARD_HOST) != 0;
            HANDLE handles[2];
            handles[0] = c->wake_event;
            handles[1] = c->stop_event;
            if (WaitForMultipleObjects(2, handles, FALSE, keyboard_host ? QL__RECONNECT_INTERVAL : INFINITE) == WAIT_OBJECT_0 + 1)
                continue;
            if (keyboard_host && TryEnterCriticalSection(&c->call_lock)) {
                ql__ensure(c);
                LeaveCriticalSection(&c->call_lock);
            }
            continue;
        }

        ql__emit(c, QL_EVENT_CONNECTED, QL_CLOSE_NONE);
        for (;;) {
            size_t pos = 0, len;
            const char* line;
            DWORD got;
            while (ql__next_line(c, &pos, &line, &len))
                ql__handle_line(c, line, len);
            ql__consume(c, pos);
            if (c->rlen > QL__MAX_MESSAGE)
                break;
            if (ql__read(pipe, c->read_event, c->stop_event, chunk, sizeof chunk, &got, INFINITE) <= 0)
                break;
            if (!ql__append(c, chunk, got))
                break;
        }
        c->rlen = 0;

        EnterCriticalSection(&c->state_lock);
        c->broken = 1;
        WakeAllConditionVariable(&c->state_cv);
        LeaveCriticalSection(&c->state_lock);
        ql__emit(c, QL_EVENT_DISCONNECTED, QL_CLOSE_NONE);
    }

    EnterCriticalSection(&c->state_lock);
    free_on_exit = c->free_on_exit;
    LeaveCriticalSection(&c->state_lock);
    if (free_on_exit)
        ql__destroy(c);
    return 0;
}

static void ql__destroy(ql_client* c)
{
    if (c->thread)
        CloseHandle(c->thread);
    if (c->pipe != INVALID_HANDLE_VALUE)
        CloseHandle(c->pipe);
    if (c->call_event) CloseHandle(c->call_event);
    if (c->read_event) CloseHandle(c->read_event);
    if (c->wake_event) CloseHandle(c->wake_event);
    if (c->stop_event) CloseHandle(c->stop_event);
    if (c->queue_event) CloseHandle(c->queue_event);
    DeleteCriticalSection(&c->call_lock);
    DeleteCriticalSection(&c->state_lock);
    free(c->app_name);
    free(c->app_version);
    free(c->response);
    free(c->rbuf);
    free(c);
}

QL_API ql_status QL_CALL ql_client_open(const ql_client_options* options, ql_client** client)
{
    ql_client* c;
    if (!client)
        return QL_E_INVALID_ARG;
    *client = NULL;

    c = (ql_client*)calloc(1, sizeof *c);
    if (!c)
        return QL_E_NO_MEMORY;
    c->pipe = INVALID_HANDLE_VALUE;
    c->timeout = QL__DEFAULT_TIMEOUT;
    InitializeCriticalSection(&c->call_lock);
    InitializeCriticalSection(&c->state_lock);
    InitializeConditionVariable(&c->state_cv);

    if (options) {
        if (QL__HAS_FIELD(options, ql_client_options, app_name) && options->app_name)
            c->app_name = ql__strdup(options->app_name);
        if (QL__HAS_FIELD(options, ql_client_options, app_version) && options->app_version)
            c->app_version = ql__strdup(options->app_version);
        if (QL__HAS_FIELD(options, ql_client_options, flags))
            c->flags = options->flags;
        if (QL__HAS_FIELD(options, ql_client_options, timeout_ms) && options->timeout_ms)
            c->timeout = options->timeout_ms;
    }

    c->call_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    c->read_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    c->wake_event = CreateEventW(NULL, FALSE, FALSE, NULL);
    c->stop_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    c->queue_event = CreateEventW(NULL, TRUE, FALSE, NULL);
    if (!c->call_event || !c->read_event || !c->wake_event || !c->stop_event || !c->queue_event
        || !ql__pipe_names(c->pipe_v2, c->pipe_v1)) {
        ql__destroy(c);
        return QL_E_IO;
    }

    c->thread = CreateThread(NULL, 0, ql__thread_main, c, 0, &c->thread_id);
    if (!c->thread) {
        ql__destroy(c);
        return QL_E_IO;
    }
    if (c->flags & QL_CLIENT_KEYBOARD_HOST)
        SetEvent(c->wake_event);

    *client = c;
    return QL_OK;
}

QL_API void QL_CALL ql_client_close(ql_client* client)
{
    ql_client* c = client;
    int on_sdk_thread;
    if (!c)
        return;

    on_sdk_thread = GetCurrentThreadId() == c->thread_id;
    EnterCriticalSection(&c->state_lock);
    c->closing = 1;
    c->free_on_exit = on_sdk_thread;
    WakeAllConditionVariable(&c->state_cv);
    LeaveCriticalSection(&c->state_lock);
    SetEvent(c->stop_event);

    /* Closed from an event callback: the SDK thread frees the client when it returns */
    if (on_sdk_thread)
        return;

    WaitForSingleObject(c->thread, INFINITE);
    ql__destroy(c);
}

QL_API ql_status QL_CALL ql_connect(ql_client* client)
{
    ql_status st;
    if (!client)
        return QL_E_INVALID_ARG;
    EnterCriticalSection(&client->call_lock);
    client->last_error[0] = '\0';
    st = ql__ensure(client);
    if (st == QL_E_NOT_RUNNING && !(client->flags & QL_CLIENT_NO_V1_FALLBACK) && ql__pipe_exists(client->pipe_v1)) {
        ql__set_error(client, "Only an older QuickLook is running");
        st = QL_E_UNSUPPORTED;
    } else if (st == QL_E_NOT_RUNNING) {
        ql__set_error(client, "QuickLook is not running");
    }
    LeaveCriticalSection(&client->call_lock);
    return st;
}

QL_API const char* QL_CALL ql_client_last_error(ql_client* client)
{
    return client ? client->last_error : "";
}

QL_API ql_status QL_CALL ql_preview_toggle(ql_client* client, const char* path, uint32_t flags, ql_result* result)
{
    return ql__execute(client, QL__OP_TOGGLE, path, flags, result, NULL);
}

QL_API ql_status QL_CALL ql_preview_open(ql_client* client, const char* path, uint32_t flags, ql_result* result)
{
    return ql__execute(client, QL__OP_OPEN, path, flags, result, NULL);
}

QL_API ql_status QL_CALL ql_preview_switch(ql_client* client, const char* path, uint32_t flags, ql_result* result)
{
    return ql__execute(client, QL__OP_SWITCH, path, flags, result, NULL);
}

static ql_status ql__execute_w(ql_client* client, ql__op op, const wchar_t* path, uint32_t flags, ql_result* result)
{
    char* utf8;
    ql_status st;
    if (result)
        *result = QL_RESULT_NONE;
    if (!path)
        return QL_E_INVALID_ARG;
    utf8 = ql__utf8(path);
    if (!utf8)
        return QL_E_INVALID_ARG;
    st = ql__execute(client, op, utf8, flags, result, NULL);
    free(utf8);
    return st;
}

QL_API ql_status QL_CALL ql_preview_toggle_w(ql_client* client, const wchar_t* path, uint32_t flags, ql_result* result)
{
    return ql__execute_w(client, QL__OP_TOGGLE, path, flags, result);
}

QL_API ql_status QL_CALL ql_preview_open_w(ql_client* client, const wchar_t* path, uint32_t flags, ql_result* result)
{
    return ql__execute_w(client, QL__OP_OPEN, path, flags, result);
}

QL_API ql_status QL_CALL ql_preview_switch_w(ql_client* client, const wchar_t* path, uint32_t flags, ql_result* result)
{
    return ql__execute_w(client, QL__OP_SWITCH, path, flags, result);
}

QL_API ql_status QL_CALL ql_preview_close(ql_client* client, uint32_t flags, ql_result* result)
{
    return ql__execute(client, QL__OP_CLOSE, NULL, flags, result, NULL);
}

QL_API ql_status QL_CALL ql_preview_reload(ql_client* client, uint32_t flags, ql_result* result)
{
    return ql__execute(client, QL__OP_RELOAD, NULL, flags, result, NULL);
}

QL_API ql_status QL_CALL ql_preview_fullscreen(ql_client* client, uint32_t flags, ql_result* result)
{
    return ql__execute(client, QL__OP_FULLSCREEN, NULL, flags, result, NULL);
}

QL_API ql_status QL_CALL ql_preview_pin(ql_client* client, uint32_t flags, ql_result* result)
{
    return ql__execute(client, QL__OP_PIN, NULL, flags, result, NULL);
}

QL_API ql_status QL_CALL ql_get_state(ql_client* client, ql_state* out)
{
    char* response = NULL;
    ql_status st;
    if (!out || !QL__HAS_FIELD(out, ql_state, path))
        return QL_E_INVALID_ARG;
    out->visible = 0;
    out->owned = 0;
    out->path = NULL;

    st = ql__execute(client, QL__OP_STATE, NULL, 0, NULL, &response);
    if (st == QL_OK) {
        ql__tok t[QL__MAX_TOKENS];
        int n = ql__jparse(response, strlen(response), t, QL__MAX_TOKENS);
        if (n > 0) {
            int visible = ql__jget(response, t, 0, "visible");
            int owned = ql__jget(response, t, 0, "owned");
            out->visible = visible >= 0 && t[visible].type == QL__J_TRUE;
            out->owned = owned >= 0 && t[owned].type == QL__J_TRUE;
            out->path = ql__jstrdup(response, t, ql__jget(response, t, 0, "path"));
        }
        free(response);
    }
    return st;
}

QL_API ql_status QL_CALL ql_get_server_info(ql_client* client, ql_server_info* out)
{
    ql_status st;
    if (!client || !out || !QL__HAS_FIELD(out, ql_server_info, version))
        return QL_E_INVALID_ARG;
    out->protocol = 0;
    out->pid = 0;
    out->version[0] = '\0';

    EnterCriticalSection(&client->call_lock);
    client->last_error[0] = '\0';
    st = ql__ensure(client);
    if (st == QL_OK) {
        EnterCriticalSection(&client->state_lock);
        out->protocol = client->server_protocol;
        out->pid = client->server_pid;
        ql__copy(out->version, sizeof out->version, client->server_version);
        LeaveCriticalSection(&client->state_lock);
    } else if (st == QL_E_NOT_RUNNING && !(client->flags & QL_CLIENT_NO_V1_FALLBACK) && ql__pipe_exists(client->pipe_v1)) {
        out->protocol = 1;
        st = QL_OK;
    } else if (st == QL_E_NOT_RUNNING) {
        ql__set_error(client, "QuickLook is not running");
    }
    LeaveCriticalSection(&client->call_lock);
    return st;
}

QL_API void QL_CALL ql_set_event_callback(ql_client* client, ql_event_callback callback, void* user_data)
{
    if (!client)
        return;
    EnterCriticalSection(&client->state_lock);
    while (client->dispatching && GetCurrentThreadId() != client->thread_id)
        SleepConditionVariableCS(&client->state_cv, &client->state_lock, INFINITE);
    client->callback = callback;
    client->callback_user = user_data;
    LeaveCriticalSection(&client->state_lock);
}

QL_API void* QL_CALL ql_event_handle(ql_client* client)
{
    return client ? client->queue_event : NULL;
}

QL_API int QL_CALL ql_poll_event(ql_client* client, ql_event* out)
{
    int got = 0;
    if (!client || !out)
        return 0;
    EnterCriticalSection(&client->state_lock);
    if (client->queue_count) {
        *out = client->queue[client->queue_head];
        client->queue_head = (client->queue_head + 1) % QL__EVENT_QUEUE;
        client->queue_count--;
        got = 1;
    }
    if (!client->queue_count)
        ResetEvent(client->queue_event);
    LeaveCriticalSection(&client->state_lock);
    return got;
}

QL_API int QL_CALL ql_is_running(void)
{
    wchar_t v2[QL__PIPE_NAME], v1[QL__PIPE_NAME];
    return ql__pipe_names(v2, v1) && (ql__pipe_exists(v2) || ql__pipe_exists(v1));
}

/* Appends arg quoted for CommandLineToArgvW */
static void ql__append_arg(wchar_t* cmd, size_t* len, const wchar_t* arg)
{
    const wchar_t* p;
    cmd[(*len)++] = L'"';
    for (p = arg;; p++) {
        size_t backslashes = 0, k;
        while (*p == L'\\') {
            backslashes++;
            p++;
        }
        if (!*p) {
            for (k = 0; k < backslashes * 2; k++)
                cmd[(*len)++] = L'\\';
            break;
        }
        for (k = 0; k < (*p == L'"' ? backslashes * 2 + 1 : backslashes); k++)
            cmd[(*len)++] = L'\\';
        cmd[(*len)++] = *p;
    }
    cmd[(*len)++] = L'"';
}

QL_API ql_status QL_CALL ql_launch_w(const wchar_t* path)
{
    wchar_t exe[32768];
    DWORD size = sizeof exe;
    wchar_t* cmd;
    size_t len = 0;
    STARTUPINFOW si;
    PROCESS_INFORMATION pi;
    BOOL ok;

    if (!path || !path[0])
        return QL_E_INVALID_ARG;
    if (RegGetValueW(HKEY_CURRENT_USER, L"Software\\QuickLook", L"ExePath", RRF_RT_REG_SZ, NULL, exe, &size) != ERROR_SUCCESS
        || GetFileAttributesW(exe) == INVALID_FILE_ATTRIBUTES)
        return QL_E_NOT_INSTALLED;

    /* Every character may need a backslash in front of it, plus quotes, spaces and the switch */
    cmd = (wchar_t*)malloc((2 * (wcslen(exe) + wcslen(path)) + 32) * sizeof(wchar_t));
    if (!cmd)
        return QL_E_NO_MEMORY;
    ql__append_arg(cmd, &len, exe);
    cmd[len++] = L' ';
    ql__append_arg(cmd, &len, path);
    memcpy(cmd + len, L" /autorun", 10 * sizeof(wchar_t));

    memset(&si, 0, sizeof si);
    si.cb = sizeof si;
    ok = CreateProcessW(exe, cmd, NULL, NULL, FALSE, 0, NULL, NULL, &si, &pi);
    free(cmd);
    if (!ok)
        return QL_E_IO;
    CloseHandle(pi.hThread);
    CloseHandle(pi.hProcess);
    return QL_OK;
}

QL_API ql_status QL_CALL ql_launch(const char* path)
{
    wchar_t* wide;
    ql_status st;
    if (!path || !path[0])
        return QL_E_INVALID_ARG;
    wide = ql__wide(path);
    if (!wide)
        return QL_E_INVALID_ARG;
    st = ql_launch_w(wide);
    free(wide);
    return st;
}

QL_API ql_status QL_CALL ql_toggle_once(const char* path)
{
    wchar_t v2[QL__PIPE_NAME], v1[QL__PIPE_NAME];
    ql__sb b;
    HANDLE h;
    DWORD written = 0;
    ql_status st;

    if (!path || !path[0])
        return QL_E_INVALID_ARG;
    if (!ql__pipe_names(v2, v1))
        return QL_E_IO;

    memset(&b, 0, sizeof b);
    ql__sb_str(&b, "{\"op\":\"preview.toggle\",\"path\":");
    ql__sb_json(&b, path);
    ql__sb_str(&b, "}\n");
    if (b.failed) {
        free(b.p);
        return QL_E_NO_MEMORY;
    }

    st = ql__open_pipe(v2, GENERIC_WRITE, 0, QL__DEFAULT_TIMEOUT, &h);
    if (st == QL_OK) {
        if (!WriteFile(h, b.p, (DWORD)b.len, &written, NULL) || written != b.len)
            st = QL_E_IO;
        CloseHandle(h);
    } else if (st == QL_E_NOT_RUNNING) {
        st = ql__v1_send(v1, "Toggle", path, "", QL__DEFAULT_TIMEOUT);
    }
    free(b.p);
    return st;
}

QL_API ql_status QL_CALL ql_toggle_once_w(const wchar_t* path)
{
    char* utf8;
    ql_status st;
    if (!path)
        return QL_E_INVALID_ARG;
    utf8 = ql__utf8(path);
    if (!utf8)
        return QL_E_INVALID_ARG;
    st = ql_toggle_once(utf8);
    free(utf8);
    return st;
}

#else /* !_WIN32 */

struct ql_client {
    int unused;
};

QL_API ql_status QL_CALL ql_client_open(const ql_client_options* options, ql_client** client)
{
    (void)options;
    if (!client)
        return QL_E_INVALID_ARG;
    *client = (ql_client*)calloc(1, sizeof(ql_client));
    return *client ? QL_OK : QL_E_NO_MEMORY;
}

QL_API void QL_CALL ql_client_close(ql_client* client) { free(client); }
QL_API ql_status QL_CALL ql_connect(ql_client* client) { (void)client; return QL_E_UNSUPPORTED; }
QL_API const char* QL_CALL ql_client_last_error(ql_client* client) { (void)client; return ""; }

#define QL__UNSUPPORTED_PATH(name, char_type) \
    QL_API ql_status QL_CALL name(ql_client* client, const char_type* path, uint32_t flags, ql_result* result) \
    { (void)client; (void)path; (void)flags; if (result) *result = QL_RESULT_NONE; return QL_E_UNSUPPORTED; }
#define QL__UNSUPPORTED(name) \
    QL_API ql_status QL_CALL name(ql_client* client, uint32_t flags, ql_result* result) \
    { (void)client; (void)flags; if (result) *result = QL_RESULT_NONE; return QL_E_UNSUPPORTED; }

QL__UNSUPPORTED_PATH(ql_preview_toggle, char)
QL__UNSUPPORTED_PATH(ql_preview_open, char)
QL__UNSUPPORTED_PATH(ql_preview_switch, char)
QL__UNSUPPORTED_PATH(ql_preview_toggle_w, wchar_t)
QL__UNSUPPORTED_PATH(ql_preview_open_w, wchar_t)
QL__UNSUPPORTED_PATH(ql_preview_switch_w, wchar_t)
QL__UNSUPPORTED(ql_preview_close)
QL__UNSUPPORTED(ql_preview_reload)
QL__UNSUPPORTED(ql_preview_fullscreen)
QL__UNSUPPORTED(ql_preview_pin)

QL_API ql_status QL_CALL ql_get_state(ql_client* client, ql_state* out) { (void)client; (void)out; return QL_E_UNSUPPORTED; }
QL_API ql_status QL_CALL ql_get_server_info(ql_client* client, ql_server_info* out) { (void)client; (void)out; return QL_E_UNSUPPORTED; }
QL_API void QL_CALL ql_set_event_callback(ql_client* client, ql_event_callback callback, void* user_data) { (void)client; (void)callback; (void)user_data; }
QL_API void* QL_CALL ql_event_handle(ql_client* client) { (void)client; return NULL; }
QL_API int QL_CALL ql_poll_event(ql_client* client, ql_event* out) { (void)client; (void)out; return 0; }
QL_API int QL_CALL ql_is_running(void) { return 0; }
QL_API ql_status QL_CALL ql_launch(const char* path) { (void)path; return QL_E_UNSUPPORTED; }
QL_API ql_status QL_CALL ql_launch_w(const wchar_t* path) { (void)path; return QL_E_UNSUPPORTED; }
QL_API ql_status QL_CALL ql_toggle_once(const char* path) { (void)path; return QL_E_UNSUPPORTED; }
QL_API ql_status QL_CALL ql_toggle_once_w(const wchar_t* path) { (void)path; return QL_E_UNSUPPORTED; }

#endif /* _WIN32 */

#ifdef __cplusplus
}
#endif

#endif /* QUICKLOOK_IMPLEMENTATION */

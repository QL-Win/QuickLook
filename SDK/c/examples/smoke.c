/*
 * Runs the SDK smoke scenario against a running QuickLook.
 * SPDX-License-Identifier: 0BSD
 */

#define QUICKLOOK_IMPLEMENTATION
#include "quicklook.h"

#include <stdio.h>
#include <string.h>

static void report(ql_client* client, const char* label, ql_status status, ql_result result)
{
    if (status == QL_OK)
        printf("%s: ok %s\n", label, ql_result_string(result));
    else
        printf("%s: error %s %s\n", label, ql_status_string(status), ql_client_last_error(client));
}

static void print_events(ql_client* client, DWORD wait_ms)
{
    static const char* const types[] = { "", "connected", "disconnected", "preview.closed" };
    static const char* const reasons[] = { "", " closed", " replaced", " detached" };
    ql_event event;
    WaitForSingleObject((HANDLE)ql_event_handle(client), wait_ms);
    while (ql_poll_event(client, &event))
        printf("event: %s%s\n", types[event.type], reasons[event.reason]);
}

int main(int argc, char** argv)
{
    const char* first = argc > 1 ? argv[1] : "C:\\Windows\\win.ini";
    const char* second = argc > 2 ? argv[2] : "C:\\Windows\\system.ini";
    ql_client_options options;
    ql_client* client;
    ql_server_info info;
    ql_state state;
    ql_result result;
    ql_status status;

    memset(&options, 0, sizeof options);
    options.struct_size = sizeof options;
    options.app_name = "smoke-c";
    options.app_version = "1.0";
    if (ql_client_open(&options, &client) != QL_OK)
        return 1;

    info.struct_size = sizeof info;
    status = ql_get_server_info(client, &info);
    if (status == QL_OK)
        printf("server: ok protocol=%d version=%s\n", info.protocol, info.version);
    else
        report(client, "server", status, QL_RESULT_NONE);
    print_events(client, 300);

    status = ql_preview_toggle(client, first, 0, &result);
    report(client, "toggle first", status, result);
    Sleep(500);

    state.struct_size = sizeof state;
    status = ql_get_state(client, &state);
    if (status == QL_OK)
        printf("state: ok visible=%s owned=%s path=%s\n", state.visible ? "true" : "false",
            state.owned ? "true" : "false", state.path ? state.path : "null");
    else
        report(client, "state", status, QL_RESULT_NONE);
    ql_state_free(&state);

    status = ql_preview_switch(client, second, 0, &result);
    report(client, "switch second", status, result);
    status = ql_preview_open(client, "C:\\definitely\\missing.txt", 0, &result);
    report(client, "open missing", status, result);
    status = ql_preview_toggle(client, "relative.txt", 0, &result);
    report(client, "toggle relative", status, result);

    status = ql_preview_close(client, 0, &result);
    report(client, "close", status, result);
    print_events(client, 1000);
    status = ql_preview_close(client, 0, &result);
    report(client, "close again", status, result);
    status = ql_preview_switch(client, first, 0, &result);
    report(client, "switch while closed", status, result);

    status = ql_preview_toggle(client, first, QL_PREVIEW_NO_WAIT, &result);
    report(client, "toggle no-wait", status, result);
    Sleep(800);
    status = ql_preview_close(client, 0, &result);
    report(client, "close", status, result);
    print_events(client, 1000);

    ql_client_close(client);
    return 0;
}

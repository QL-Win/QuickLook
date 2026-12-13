// Runs the SDK smoke scenario against a running QuickLook.
// SPDX-License-Identifier: 0BSD

#include <quicklook.hpp>

#include <cstdio>
#include <string>
#include <thread>

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

namespace {

void report(const ql::Client& client, const char* label, const ql::Expected<ql::Result>& result)
{
    if (result)
        std::printf("%s: ok %s\n", label, ql::toString(*result));
    else
        std::printf("%s: error %s %s\n", label, ql::toString(result.status()), client.lastError().c_str());
}

void printEvents(ql::Client& client, DWORD waitMs)
{
    WaitForSingleObject(static_cast<HANDLE>(client.eventHandle()), waitMs);
    while (auto event = client.pollEvent()) {
        static const char* const types[] = { "", "connected", "disconnected", "preview.closed" };
        static const char* const reasons[] = { "", " closed", " replaced", " detached" };
        std::printf("event: %s%s\n", types[static_cast<int>(event->type)], reasons[static_cast<int>(event->reason)]);
    }
}

} // namespace

int main(int argc, char** argv)
{
    using namespace std::chrono_literals;

    const std::string first = argc > 1 ? argv[1] : "C:\\Windows\\win.ini";
    const std::string second = argc > 2 ? argv[2] : "C:\\Windows\\system.ini";

    ql::ClientOptions options;
    options.appName = "smoke-cpp";
    options.appVersion = "1.0";
    ql::Client client(options);

    if (auto info = client.serverInfo())
        std::printf("server: ok protocol=%d version=%s\n", info->protocol, info->version.c_str());
    else
        std::printf("server: error %s %s\n", ql::toString(info.status()), client.lastError().c_str());
    printEvents(client, 300);

    report(client, "toggle first", client.toggle(first));
    std::this_thread::sleep_for(500ms);

    if (auto state = client.state())
        std::printf("state: ok visible=%s owned=%s path=%s\n", state->visible ? "true" : "false",
            state->owned ? "true" : "false", state->path.empty() ? "null" : state->path.string().c_str());
    else
        std::printf("state: error %s %s\n", ql::toString(state.status()), client.lastError().c_str());

    report(client, "switch second", client.switchTo(second));
    report(client, "open missing", client.open("C:\\definitely\\missing.txt"));
    report(client, "toggle relative", client.toggle("relative.txt"));

    report(client, "close", client.close());
    printEvents(client, 1000);
    report(client, "close again", client.close());
    report(client, "switch while closed", client.switchTo(first));

    ql::PreviewOptions noWait;
    noWait.noWait = true;
    report(client, "toggle no-wait", client.toggle(first, noWait));
    std::this_thread::sleep_for(800ms);
    report(client, "close", client.close());
    printEvents(client, 1000);
    return 0;
}

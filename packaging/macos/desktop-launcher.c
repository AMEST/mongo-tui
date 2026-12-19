#include <libgen.h>
#include <limits.h>
#include <mach-o/dyld.h>
#include <stdint.h>
#include <stdio.h>
#include <unistd.h>

#if defined(__arm64__)
#define MONGO_TUI_EXECUTABLE "mongo-tui-arm64"
#elif defined(__x86_64__)
#define MONGO_TUI_EXECUTABLE "mongo-tui-x86_64"
#else
#error Unsupported macOS architecture
#endif

int main(void)
{
    char launcher[PATH_MAX];
    uint32_t size = sizeof launcher;
    if (_NSGetExecutablePath(launcher, &size) != 0) {
        fputs("Could not locate the MangoTui launcher.\n", stderr);
        return 1;
    }

    char executable[PATH_MAX];
    int length = snprintf(executable, sizeof executable, "%s/%s", dirname(launcher), MONGO_TUI_EXECUTABLE);
    if (length < 0 || (size_t)length >= sizeof executable) {
        fputs("MangoTui executable path is too long.\n", stderr);
        return 1;
    }

    char *const arguments[] = { executable, "ui", NULL };
    execv(executable, arguments);
    perror("Could not launch MangoTui");
    return 1;
}

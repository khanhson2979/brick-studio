/*
 * scenehost.c - renders a scene with the PRODUCTION renderer on the PC (Brick Studio preview).
 * Same code as the Brick (device/pcmon.c + scene.inc), so preview and device cannot diverge.
 *
 * Usage (cwd = folder holding scene.txt and its assets):
 *   scenehost <fonts.bin> <scene.txt> <out.bmp> <time-seconds> [telemetry-line]
 * Exit 0 ok, 3 = scene/asset invalid. No telemetry line -> widgets render "--" (honest "no data").
 */
#define PCMON_QA
#include <time.h>
#ifndef CLOCK_MONOTONIC
#define CLOCK_MONOTONIC 1
#endif
static int qa_clock_gettime(int clk, struct timespec *ts) { (void)clk; ts->tv_sec = 1000; ts->tv_nsec = 0; return 0; }
#define clock_gettime qa_clock_gettime

#include "pcmon.c"

static void write_bmp(const char *path, const uint32_t *px) {
    FILE *f = fopen(path, "wb");
    if (!f) return;
    int row = W * 3, size = row * H;
    unsigned char hdr[54] = {0};
    unsigned fsz = 54 + size;
    hdr[0] = 'B'; hdr[1] = 'M';
    hdr[2] = fsz & 255; hdr[3] = (fsz >> 8) & 255; hdr[4] = (fsz >> 16) & 255; hdr[5] = (fsz >> 24) & 255;
    hdr[10] = 54; hdr[14] = 40;
    hdr[18] = W & 255; hdr[19] = (W >> 8) & 255; hdr[22] = H & 255; hdr[23] = (H >> 8) & 255;
    hdr[26] = 1; hdr[28] = 24;
    hdr[34] = size & 255; hdr[35] = (size >> 8) & 255; hdr[36] = (size >> 16) & 255; hdr[37] = (size >> 24) & 255;
    fwrite(hdr, 1, 54, f);
    unsigned char *line = malloc(row);
    for (int y = H - 1; y >= 0; y--) {
        const uint32_t *s = px + (size_t)y * W;
        for (int x = 0; x < W; x++) { line[x * 3] = s[x] & 255; line[x * 3 + 1] = (s[x] >> 8) & 255; line[x * 3 + 2] = (s[x] >> 16) & 255; }
        fwrite(line, 1, row, f);
    }
    free(line);
    fclose(f);
}

/* Serve mode (Brick Studio live preview): one long-lived process, commands on stdin, frames on stdout.
 *   C <dir>            change to the scene's folder
 *   S <scene file>     (re)load the scene; widget values carry over so numbers keep rolling
 *   T <telemetry>      latest telemetry line          N   no telemetry (widgets show "--")
 *   R <t> <dt>         render at time t -> 1 status byte (0 ok, 3 no valid scene), then W*H*4 BGRA bytes
 *   Q                  quit
 */
#include <fcntl.h>
#include <io.h>
#include <unistd.h>
static int serve(void) {
    static char line[LINEBUF + 64];
    _setmode(_fileno(stdout), _O_BINARY);
    int live = 0;
    while (fgets(line, sizeof line, stdin)) {
        size_t n = strlen(line);
        while (n && (line[n - 1] == '\n' || line[n - 1] == '\r')) line[--n] = 0;
        char *cmd = line;
        while (*cmd && (*cmd < 'A' || *cmd > 'Z')) cmd++;        /* tolerate a byte-order mark or stray bytes before the command */
        n = strlen(cmd);
        char *arg = n > 2 ? cmd + 2 : cmd + n;
        switch (cmd[0]) {
        case 'Q': return 0;
        case 'C': if (chdir(arg) != 0) fprintf(stderr, "chdir failed: [%s]\n", arg); break;
        case 'S': {
            Scene *ns = sc_load(arg);
            if (!ns) fprintf(stderr, "scene not loaded: [%s]\n", arg);
            if (ns && g_scene)
                for (int i = 0; i < ns->n && i < g_scene->n; i++)
                    if (!strcmp(ns->L[i].sid, g_scene->L[i].sid)) ns->L[i].cur = g_scene->L[i].cur;
            sc_free(g_scene); g_scene = ns;
            break; }
        case 'T': parse_line(arg); live = have_data; break;
        case 'N': live = 0; break;
        case 'P': sc_manual = 1; sc_cur = atoi(arg); if (sc_cur < 0) sc_cur = 0; break;      /* screen to render */
        case 'G': sc_goto(sc_cur + atoi(arg)); break;                                        /* as L / R on the Brick: +1 next, -1 previous (slides) */
        case 'R': {
            double t = 0, dt = 0.033;
            sscanf(arg, "%lf %lf", &t, &dt);
            unsigned char st = g_scene ? 0 : 3;
            fwrite(&st, 1, 1, stdout);
            if (g_scene) {
                g_time = t; g_dt = (float)dt; a_k = (float)(dt / (dt + 0.12)); g_live = live;
                for (int i = 0; i < g_scene->n; i++)
                    if (g_scene->L[i].an) sc_anim_seek(g_scene->L[i].an, t);
                draw_scene();
                fwrite(bb, 4, (size_t)W * H, stdout);
            }
            fflush(stdout);
            break; }
        }
    }
    return 0;
}

int main(int argc, char **argv) {
    if (argc == 3 && !strcmp(argv[2], "--serve")) {
        if (fonts_load(argv[1])) return 2;
        bb = malloc(sizeof(uint32_t) * W * H);
        if (!bb) return 2;
        g_scroll = 1.0f;
        return serve();
    }
    if (argc < 5) { fprintf(stderr, "usage: scenehost <fonts.bin> <scene.txt> <out.bmp> <t> [telemetry]\n"); return 2; }
    if (fonts_load(argv[1])) return 2;
    bb = malloc(sizeof(uint32_t) * W * H);
    if (!bb) return 2;
    g_time = atof(argv[4]); g_scroll = 1.0f; g_dt = 0.016f; a_k = 1.0f;
    if (argc >= 6 && argv[5][0]) {
        char line[LINEBUF];
        snprintf(line, sizeof line, "%s", argv[5]);
        parse_line(line);
    }
    g_live = have_data;
    g_scene = sc_load(argv[2]);
    if (!g_scene) return 3;
    for (int i = 0; i < g_scene->n; i++)
        if (g_scene->L[i].an) sc_anim_seek(g_scene->L[i].an, g_time);
    draw_scene();
    write_bmp(argv[3], bb);
    return 0;
}

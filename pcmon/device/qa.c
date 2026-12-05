/*
 * qa.c - deterministic offscreen visual-QA harness for the Brick renderer.
 *
 * Builds the SAME production renderer (device/pcmon.c) on a PC host, injects a frozen clock and a
 * fixed telemetry fixture, renders one frame of a chosen theme+page into the back buffer, writes a
 * native-size 1024x768 BMP, and asserts layout invariants from the real rasterised glyph ink:
 *   - nothing clipped outside the canvas
 *   - no divider within 8 px of heading/label ink (PLAN K layout)
 *   - no overlapping text (PLAN K layout)
 *   - all dividers inside the canvas
 * Exits non-zero on any failure. No framebuffer, socket, input or hardware access.
 *
 * Usage: qa <fonts.bin> <themeIdx> <page> <out.bmp> <fixture-line>
 *        qa --bench-tr      checksums of every screen change, to compare with "pcmon.elf --bench-tr" on the Brick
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
    if (!f) { fprintf(stderr, "cannot write %s\n", path); return; }
    int row = W * 3;                       /* 1024*3 = 3072, already 4-byte aligned */
    int size = row * H;
    unsigned char hdr[54] = {0};
    hdr[0] = 'B'; hdr[1] = 'M';
    unsigned fsz = 54 + size;
    hdr[2] = fsz; hdr[3] = fsz >> 8; hdr[4] = fsz >> 16; hdr[5] = fsz >> 24;
    hdr[10] = 54;
    hdr[14] = 40;
    hdr[18] = W & 255; hdr[19] = (W >> 8) & 255;
    hdr[22] = H & 255; hdr[23] = (H >> 8) & 255;
    hdr[26] = 1; hdr[28] = 24;
    hdr[34] = size; hdr[35] = size >> 8; hdr[36] = size >> 16; hdr[37] = size >> 24;
    fwrite(hdr, 1, 54, f);
    unsigned char *line = malloc(row);
    for (int y = H - 1; y >= 0; y--) {     /* BMP is bottom-up */
        const uint32_t *s = px + (size_t)y * W;
        for (int x = 0; x < W; x++) {
            uint32_t p = s[x];
            line[x * 3 + 0] = p & 255;        /* B */
            line[x * 3 + 1] = (p >> 8) & 255; /* G */
            line[x * 3 + 2] = (p >> 16) & 255;/* R */
        }
        fwrite(line, 1, row, f);
    }
    free(line);
    fclose(f);
}

static int overlaps_x(const QaBox *a, const QaBox *b) { return a->x0 <= b->x1 && b->x0 <= a->x1; }

/* returns number of failures, printing each */
static int run_checks(const char *caseid, int plank) {
    int fails = 0;
    if (qa_clip > 0) { printf("  FAIL %s: %d string(s) clipped outside canvas\n", caseid, qa_clip); fails++; }

    for (int i = 0; i < qa_nbox; i++) {
        QaBox *b = &qa_box[i];
        if (b->x0 < 0 || b->y0 < 0 || b->x1 >= W || b->y1 >= H)
            { printf("  FAIL %s: %s '%s' out of bounds [%d,%d,%d,%d]\n", caseid, b->kind ? "divider" : "text", b->tag, b->x0, b->y0, b->x1, b->y1); fails++; }
    }
    if (!plank) return fails;             /* legacy: appearance grandfathered, only bounds enforced */

    /* divider must keep >=8 px from any text ink it spans horizontally */
    for (int d = 0; d < qa_nbox; d++) {
        if (qa_box[d].kind != 1) continue;
        for (int t = 0; t < qa_nbox; t++) {
            if (qa_box[t].kind != 0 || !overlaps_x(&qa_box[d], &qa_box[t])) continue;
            int gap = qa_box[d].y0 - qa_box[t].y1;
            if (gap < 0) gap = qa_box[t].y0 - qa_box[d].y1;
            if (gap < 8) { printf("  FAIL %s: divider y=%d within %dpx of text '%s' [y %d..%d]\n",
                                   caseid, qa_box[d].y0, gap < 0 ? 0 : gap, qa_box[t].tag, qa_box[t].y0, qa_box[t].y1); fails++; }
        }
    }
    /* no two text boxes may overlap by more than a hair */
    for (int i = 0; i < qa_nbox; i++) {
        if (qa_box[i].kind != 0) continue;
        for (int j = i + 1; j < qa_nbox; j++) {
            if (qa_box[j].kind != 0) continue;
            int ox = (qa_box[i].x1 < qa_box[j].x1 ? qa_box[i].x1 : qa_box[j].x1) - (qa_box[i].x0 > qa_box[j].x0 ? qa_box[i].x0 : qa_box[j].x0);
            int oy = (qa_box[i].y1 < qa_box[j].y1 ? qa_box[i].y1 : qa_box[j].y1) - (qa_box[i].y0 > qa_box[j].y0 ? qa_box[i].y0 : qa_box[j].y0);
            if (ox >= 4 && oy >= 4) { printf("  FAIL %s: text overlap '%s' x '%s' (%dx%d px)\n",
                                              caseid, qa_box[i].tag, qa_box[j].tag, ox, oy); fails++; }
        }
    }
    return fails;
}

int main(int argc, char **argv) {
    /* the same check the Brick build answers to: its "drawn" numbers must equal the ones printed here */
    if (argc > 1 && !strcmp(argv[1], "--bench-tr")) return bench_transitions();
    if (argc < 6) { fprintf(stderr, "usage: qa <fonts.bin> <themeIdx> <page> <out.bmp> <fixture>\n"); return 2; }
    const char *fonts = argv[1];
    int theme_idx = atoi(argv[2]);
    int page = atoi(argv[3]);
    const char *out = argv[4];
    const char *fixture = argv[5];
    if (theme_idx < 0 || theme_idx >= NTHEME) { fprintf(stderr, "bad theme %d\n", theme_idx); return 2; }

    if (fonts_load(fonts)) { fprintf(stderr, "fonts_load failed\n"); return 2; }
    bb = malloc(sizeof(uint32_t) * W * H);
    if (!bb) return 2;

    cur_theme = theme_idx; th = &themes[theme_idx]; cur_page = page;
    g_time = 1234.0; g_scroll = 1.0f; g_dt = 0.016f; a_k = 1.0f;   /* frozen; a_k=1 snaps eased values */

    char line[LINEBUF];
    snprintf(line, sizeof line, "%s", fixture);
    parse_line(line);

    qa_on = 1; qa_nbox = 0; qa_clip = 0;
    if (page >= 100) {
        /* a change of screen caught on the way: page = 100 + effect * 10 + step. Steps 0..2 are early, half-way
           and late going forward, step 3 is half-way going back. The two screens are the theme's two pages.
           These are composites of two finished screens, so nothing is measured here - they are for the eye. */
        static const double at[] = { 0.2, 0.5, 0.8, 0.5 };
        int kind = (page - 100) / 10, step = (page - 100) % 10;
        if (kind >= TR_N || step > 3) { fprintf(stderr, "bad transition page %d\n", page); return 2; }
        qa_on = 0;
        sc_prev = malloc(sizeof(uint32_t) * W * H); sc_tmp = malloc(sizeof(uint32_t) * W * H);
        if (!sc_prev || !sc_tmp) return 2;
        cur_page = 0; draw_dashboard(1);
        memcpy(sc_prev, bb, sizeof(uint32_t) * W * H);
        cur_page = 1; draw_dashboard(1);
        sc_transition(kind, at[step], step == 3 ? -1 : 1, th->accent);
    } else if (page >= 90) {
        /* system screens: 90 waiting (USB in), 91 waiting (USB out), 92 countdown at 5, 93 countdown at 1, 94 the flash */
        have_data = 0; g_time = 1234.3;
        g_usb = page == 91 ? 0 : 1;
        if (page >= 92) { g_bye_len = 5; g_bye_at = mono_now() - (page == 92 ? 0.5 : page == 93 ? 4.5 : 5.3); draw_shutdown(); }
        else draw_waiting();
    } else if (page == 2) {
        /* the Media screen of the PLAN K template: same frame and geometry Brick Studio emits */
        g_nscr = 3; g_scr = 2;
        draw_bg(); sec_header(40, 0, W - 80, 1); pk_rule(40, PK_HDR_RULE, 944); sec_footer(40, 736, W - 80);
        sec_media(40, 66, 944, 560);
    } else if (page == 3) {
        /* the custom block as Brick Studio places it (left column), beside a built-in block for comparison */
        g_nscr = 3; g_scr = 1; g_live = 1;
        draw_bg(); sec_header(40, 0, W - 80, 1); pk_rule(40, PK_HDR_RULE, 944); sec_footer(40, 736, W - 80);
        sec_custom(40, 66, 432, 296);            /* the standard block: three rows */
        pk_rule(40, 374, 432);
        sec_custom(40, 380, 432, 340);           /* four rows */
        sec_custom(552, 66, 432, 372);           /* made taller in free placement: all five rows */
    } else if (page == 4 || page == 5) {
        /* the POWER block beside a built-in block, memory under it. Page 5: the PC sends no estimate, so the
           big number is the measured sum. A screen with a POWER block has no power figure in its header. */
        g_nscr = 3; g_scr = 1; g_live = 1; g_hdr_power = 0;
        if (page == 5) st.sysw = -1;
        draw_bg(); sec_header(40, 0, W - 80, 1); pk_rule(40, PK_HDR_RULE, 944); sec_footer(40, 736, W - 80);
        sec_power(40, 66, 432); sec_coolant(552, 66, 432);
        pk_rule(40, 374, 944);
        sec_ram(40, 380, 432); sec_drives(552, 380, 432);
    } else if (have_data) draw_dashboard(1); else draw_waiting();
    qa_on = 0;

    write_bmp(out, bb);

    char caseid[64];
    snprintf(caseid, sizeof caseid, "%s/p%d", th->name, page);
    int fails = run_checks(caseid, th->layout == LAYOUT_PLANK || page >= 90);
    if (!fails) printf("  PASS %s (%d elements)\n", caseid, qa_nbox);
    return fails ? 1 : 0;
}

/*
 * pcmon - PC stats display for TrimUI Brick Pro (NextUI, tg5040).
 *
 * Draws straight to /dev/fb0. Receives stats as text lines on a TCP socket bound to
 * 127.0.0.1 only (reachable from the PC through "adb forward" over the USB cable).
 * It never sends anything back and never executes anything it receives.
 *
 * Exit: B or MENU button, or SIGTERM.
 */
#include <errno.h>
#include <math.h>
#include <signal.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
/* PCMON_QA builds the same renderer on a PC host for the offscreen visual-QA harness (qa.c),
   so the Linux framebuffer / socket / input / main loop below are device-only. */
#ifndef PCMON_QA
#include <fcntl.h>
#include <poll.h>
#include <unistd.h>
#include <arpa/inet.h>
#include <netinet/in.h>
#include <sys/ioctl.h>
#include <sys/mman.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <linux/fb.h>
#include <linux/input.h>
#endif

#define PORT 47800
#define W 1024
#define H 768
#define HIST 120
#define MAXDISK 5
#define LINEBUF 4096

/* ---------- theme engine ----------
   A theme carries a palette plus a layout id, so themes differ in composition, not only color.
   Two layouts exist today: CARDS (the legacy rounded 2x2 dashboard) and PLANK (PLAN K Industrial
   Precision: flat editorial, large hero metrics, thin rules, sparklines, generous negative space).
   New themes/layouts build on this struct. Colors are 0xRRGGBB. */
#define LAYOUT_CARDS 0
#define LAYOUT_PLANK 1
typedef struct {
    const char *name;
    uint32_t bg, card, well, track, text, dim;   /* surfaces and text */
    uint32_t cpu, gpu, ram, net;                 /* per-metric accent / graph trace */
    uint32_t hot, ok;                            /* alarm / healthy */
    uint32_t accent, rule;                       /* primary accent; thin divider colour */
    uint8_t layout;
} Theme;

static const Theme themes[] = {
    /* name        bg        card      well      track     text      dim       cpu       gpu       ram       net       hot       ok        accent    rule      layout */
    { "PLAN K",    0x202320, 0x2a2f2b, 0x1a1e1b, 0x41463f, 0xe8e6dd, 0x858b87, 0xc3d2a5, 0xa9bd86, 0xcdd8b8, 0x858b87, 0xe0795e, 0xc3d2a5, 0xc3d2a5, 0x4a504a, LAYOUT_PLANK },
    { "MIDNIGHT",  0x0b0f14, 0x161c25, 0x10151c, 0x263040, 0xe8eef4, 0x8794a3, 0x4cc2ff, 0x7be05c, 0xc79bf2, 0xffb454, 0xff5d5d, 0x4ade80, 0x4cc2ff, 0x263040, LAYOUT_CARDS },
    { "SYNTHWAVE", 0x12071f, 0x1f0f33, 0x170a27, 0x3a2158, 0xf6e9ff, 0xa58bc4, 0x00e5ff, 0xff4fd8, 0xb388ff, 0xffd166, 0xff3b6b, 0x5cf2c0, 0x00e5ff, 0x3a2158, LAYOUT_CARDS },
    { "AMBER",     0x0a0700, 0x171003, 0x100b02, 0x33240a, 0xffc24a, 0x9a7426, 0xffb000, 0xffd27a, 0xff8c1a, 0xffe0a3, 0xff4d2e, 0xffc24a, 0xffb000, 0x33240a, LAYOUT_CARDS },
    { "MATRIX",    0x020a04, 0x07160b, 0x041008, 0x12331c, 0xb9ffc9, 0x4f9e63, 0x39ff7a, 0x9dff5c, 0x2ee6a6, 0xd4ff8a, 0xff5a4f, 0x39ff7a, 0x39ff7a, 0x12331c, LAYOUT_CARDS },
    { "CRIMSON",   0x0f0608, 0x1c0d11, 0x14090c, 0x3a1b22, 0xffe9ec, 0xb08a91, 0xff4d5e, 0xff9f43, 0xff6fa3, 0xffd166, 0xffffff, 0x7be05c, 0xff4d5e, 0x3a1b22, LAYOUT_CARDS },
    { "ARCTIC",    0xe9eef3, 0xffffff, 0xf1f5f9, 0xd3dce6, 0x0f1b2a, 0x62748a, 0x0a84ff, 0x16a34a, 0x7c3aed, 0xd97706, 0xdc2626, 0x16a34a, 0x0a84ff, 0xd3dce6, LAYOUT_CARDS },
    { "MONO",      0x000000, 0x0e0e0e, 0x080808, 0x2a2a2a, 0xffffff, 0x8c8c8c, 0xffffff, 0xd9d9d9, 0xbfbfbf, 0xa6a6a6, 0xff5d5d, 0xffffff, 0xffffff, 0x2a2a2a, LAYOUT_CARDS },
    { "CRT",       0x020a02, 0x061206, 0x030c03, 0x0d3310, 0x4aff6a, 0x2a914a, 0x4aff6a, 0x7dff8c, 0x39ffba, 0xaaff66, 0xff6a4a, 0x4aff6a, 0x4aff6a, 0x14451c, LAYOUT_PLANK },
};
#define NTHEME ((int)(sizeof themes / sizeof themes[0]))
static const Theme *th = &themes[0];

/* ---------- effect layers ----------
   Effects are an independent layer, configured per theme (a parallel table, not baked into the
   palette), and drawn as an overlay after the dashboard. Reduced-motion tones them down. This is
   the base the fuller VFX library (glitch, scramble, particles, ...) extends; it adds no runtime
   dependency and never touches hardware. Index matches themes[]. */
typedef struct { uint8_t scanlines, vignette, flicker; } ThemeFx;
static const ThemeFx theme_fx[NTHEME] = {
    [8] = { 1, 1, 1 },         /* CRT: scanlines + edge vignette + subtle flicker */
};
static int g_reduce_motion;
static int g_go_seq = -1, g_go_want = -1;   /* "go=<n>:<screen>" from the PC: show that screen of the scene (n changes with every request) */

#define C_BG     (th->bg)
#define C_CARD   (th->card)
#define C_WELL   (th->well)
#define C_TRACK  (th->track)
#define C_TEXT   (th->text)
#define C_DIM    (th->dim)
#define C_CPU    (th->cpu)
#define C_GPU    (th->gpu)
#define C_RAM    (th->ram)
#define C_NET    (th->net)
#define C_HOT    (th->hot)
#define C_OK     (th->ok)
#define C_ACCENT (th->accent)
#define C_RULE   (th->rule)

/* ---------- framebuffer ---------- */
static uint32_t *bb;            /* back buffer W*H, 0xAARRGGBB (also the QA render target) */
static uint32_t *g_wall;        /* optional wallpaper layer, W*H 0xRRGGBB (preprocessed on the PC), or NULL */
static int g_wall_on = 1;       /* wallpaper shown when a file is loaded; token "wall=0" hides it */
static uint32_t *g_logo;        /* logo/overlay layer, w*h 0xAARRGGBB with alpha (static or the live anim frame) */
static int g_logo_w, g_logo_h, g_logo_x = -1, g_logo_y = -1, g_logo_on = 1, g_logo_fx;  /* x/y -1 = centered */
/* animated logo (PBAN): one frame is streamed from the cached file at a time (bounded RAM) */
static FILE *g_anim_f;
static int g_anim_n, g_anim_loop, g_anim_loops, g_anim_cur = -1;
static long g_anim_off[256];
static uint16_t g_anim_delay[256];
static double g_anim_t0;

#ifndef PCMON_QA
static uint8_t *fbmem;
static size_t fbmem_len;
static int fbfd = -1;
static struct fb_var_screeninfo vinfo, vinfo_orig;
static struct fb_fix_screeninfo finfo;
static int fb_flip, fb_page;

static int fb_init(void) {
    fbfd = open("/dev/fb0", O_RDWR);
    if (fbfd < 0) { perror("open fb0"); return -1; }
    if (ioctl(fbfd, FBIOGET_VSCREENINFO, &vinfo) || ioctl(fbfd, FBIOGET_FSCREENINFO, &finfo)) {
        perror("fb ioctl"); return -1;
    }
    vinfo_orig = vinfo;
    if (vinfo.bits_per_pixel != 32 || vinfo.xres != W || vinfo.yres != H) {
        fprintf(stderr, "unsupported screen %ux%u@%u\n", vinfo.xres, vinfo.yres, vinfo.bits_per_pixel);
        return -1;
    }
    /* two screens of video memory when available: draw the hidden one, then flip (no tearing) */
    fb_flip = vinfo.yres_virtual >= 2 * H && finfo.smem_len >= (size_t)finfo.line_length * 2 * H;
    fbmem_len = (size_t)finfo.line_length * H * (fb_flip ? 2 : 1);
    fbmem = mmap(NULL, fbmem_len, PROT_READ | PROT_WRITE, MAP_SHARED, fbfd, 0);
    if (fbmem == MAP_FAILED) { perror("mmap fb"); return -1; }
    bb = malloc(sizeof(uint32_t) * W * H);
    if (!bb) return -1;
    vinfo.xoffset = 0; vinfo.yoffset = 0;
    ioctl(fbfd, FBIOPAN_DISPLAY, &vinfo);
    return 0;
}

static void fb_present(void) {
    int page = fb_flip ? !fb_page : 0;
    uint8_t *dst = fbmem + (size_t)page * H * finfo.line_length;
    for (int y = 0; y < H; y++)
        memcpy(dst + (size_t)y * finfo.line_length, bb + (size_t)y * W, W * 4);
    vinfo.yoffset = page * H;
    if (ioctl(fbfd, FBIOPAN_DISPLAY, &vinfo) && page) {
        /* the driver refused to flip: fall back to drawing the visible screen directly */
        fb_flip = 0; vinfo.yoffset = 0;
        memcpy(fbmem, dst, (size_t)H * finfo.line_length);
        ioctl(fbfd, FBIOPAN_DISPLAY, &vinfo);
        page = 0;
    }
    fb_page = page;
}

static void fb_close(void) {
    if (fbmem && fbmem != MAP_FAILED) {
        memset(fbmem, 0, fbmem_len);
        ioctl(fbfd, FBIOPAN_DISPLAY, &vinfo_orig);
        munmap(fbmem, fbmem_len);
    }
    if (fbfd >= 0) close(fbfd);
}
#endif /* !PCMON_QA */

/* ---------- QA instrumentation (offscreen visual-QA harness only) ----------
   Records the real ink bounds of every drawn string and every divider rect so the harness can
   assert: nothing clipped out of the 1024x768 canvas, no divider touching heading ink, and no
   overlapping text in the PLAN K layout. Ink bounds come from the actual rasterized glyph alpha. */
#ifdef PCMON_QA
typedef struct { short x0, y0, x1, y1; unsigned char kind; char tag[24]; } QaBox;   /* kind 0=text ink, 1=divider */
static QaBox qa_box[4096];
static int qa_nbox, qa_on, qa_clip;
static void qa_log(int kind, int x0, int y0, int x1, int y1, const char *tag) {
    if (!qa_on || qa_nbox >= 4096) return;
    QaBox *b = &qa_box[qa_nbox++];
    b->x0 = (short)x0; b->y0 = (short)y0; b->x1 = (short)x1; b->y1 = (short)y1; b->kind = (unsigned char)kind;
    snprintf(b->tag, sizeof b->tag, "%s", tag ? tag : "");
}
#endif

/* ---------- drawing ---------- */
static inline uint32_t mix(uint32_t d, uint32_t s, unsigned a) {
    unsigned ia = 255 - a;
    unsigned r = (((s >> 16) & 255) * a + ((d >> 16) & 255) * ia) / 255;
    unsigned g = (((s >> 8) & 255) * a + ((d >> 8) & 255) * ia) / 255;
    unsigned b = ((s & 255) * a + (d & 255) * ia) / 255;
    return 0xff000000u | (r << 16) | (g << 8) | b;
}

static void rect(int x, int y, int w, int h, uint32_t c, unsigned a) {
    if (x < 0) { w += x; x = 0; }
    if (y < 0) { h += y; y = 0; }
    if (x + w > W) w = W - x;
    if (y + h > H) h = H - y;
    if (w <= 0 || h <= 0) return;
    for (int j = y; j < y + h; j++) {
        uint32_t *p = bb + (size_t)j * W + x;
        if (a >= 255) for (int i = 0; i < w; i++) p[i] = 0xff000000u | c;
        else for (int i = 0; i < w; i++) p[i] = mix(p[i], c, a);
    }
}

/* a scene with dash=1 draws the theme dashboard over its own backdrop: the theme then skips its
   background fill (g_under) and its cards and graph wells become translucent (g_panel_a) */
static int g_under;
static unsigned g_panel_a = 255;

/* section titles a scene may rename ("N CPU=PROCESSOR"); empty table = the built-in names */
#define LB_MAX 12
static char g_lbk[LB_MAX][12], g_lbv[LB_MAX][16];
static int g_nlb;
/* a section drawn as a scene layer may carry its own title; screens of the running scene (0 = none) */
static int g_live;               /* fresh telemetry present (scenes show values, otherwise "--") */
static const char *g_sec_label;
static int g_nscr, g_scr;
static const char *LB(const char *k);
static const char *SL(const char *k) { return g_sec_label && *g_sec_label ? g_sec_label : LB(k); }
static const char *LB(const char *k) {
    for (int i = 0; i < g_nlb; i++) if (!strcmp(g_lbk[i], k)) return g_lbv[i];
    return k;
}

/* rounded rectangle, radius r */
static void rrect(int x, int y, int w, int h, int r, uint32_t c) {
    if (r * 2 > h) r = h / 2;
    if (r * 2 > w) r = w / 2;
    for (int j = 0; j < h; j++) {
        int inset = 0;
        int dy = j < r ? r - j : (j >= h - r ? j - (h - r - 1) : 0);
        if (dy > 0) {
            int dx = 0;
            while (dx < r && (r - dx) * (r - dx) + dy * dy > r * r) dx++;
            inset = dx;
        }
        rect(x + inset, y + j, w - 2 * inset, 1, c, g_panel_a);
    }
}

static void disc(int cx, int cy, int r, uint32_t c) {
    for (int j = -r; j <= r; j++) {
        int dx = 0;
        while ((dx + 1) * (dx + 1) + j * j <= r * r) dx++;
        rect(cx - dx, cy + j, 2 * dx + 1, 1, c, 255);
    }
}

/* small arrow: dir>0 points down, else up */
static void arrow(int x, int y, int s, int down, uint32_t c) {
    for (int j = 0; j < s; j++) {
        int half = down ? (s - 1 - j) : j;
        rect(x + s - half, y + j, 2 * half + 1, 1, c, 255);
    }
}

/* ---------- fonts ---------- */
#define NFONT 7
#define FPAD 3
/* slot order matches pc/gen-font.ps1:
   F_S small labels, F_M values, F_L percent sign, F_XL big digits, F_T titles, F_C clock, F_N medium digits */
enum { F_S, F_M, F_L, F_XL, F_T, F_C, F_N };
typedef struct {
    int height, ascent, count;
    uint16_t *adv, *bw;
    uint8_t **px;
} Font;
static Font fonts[NFONT];

static int fonts_load(const char *path) {
    FILE *f = fopen(path, "rb");
    if (!f) { perror(path); return -1; }
    char magic[4]; uint32_t n;
    if (fread(magic, 1, 4, f) != 4 || memcmp(magic, "PCF2", 4) || fread(&n, 4, 1, f) != 1 || n != NFONT) goto bad;
    for (int i = 0; i < NFONT; i++) {
        uint32_t h, asc, cnt;
        if (fread(&h, 4, 1, f) != 1 || fread(&asc, 4, 1, f) != 1 || fread(&cnt, 4, 1, f) != 1 ||
            h > 400 || asc > 400 || cnt < 96 || cnt > 256) goto bad;
        Font *ft = &fonts[i];
        ft->height = h; ft->ascent = asc; ft->count = cnt;
        ft->adv = calloc(cnt, 2); ft->bw = calloc(cnt, 2); ft->px = calloc(cnt, sizeof(uint8_t *));
        if (!ft->adv || !ft->bw || !ft->px) goto bad;
        for (uint32_t g = 0; g < cnt; g++) {
            uint16_t v[2];
            if (fread(v, 2, 2, f) != 2 || v[1] > 600) goto bad;
            ft->adv[g] = v[0]; ft->bw[g] = v[1];
        }
        for (uint32_t g = 0; g < cnt; g++) {
            size_t sz = (size_t)ft->bw[g] * h;
            ft->px[g] = malloc(sz ? sz : 1);
            if (!ft->px[g] || fread(ft->px[g], 1, sz, f) != sz) goto bad;
        }
    }
    fclose(f);
    return 0;
bad:
    fprintf(stderr, "bad font file %s\n", path);
    fclose(f);
    return -1;
}

static int text_w(int fi, const char *s) {
    Font *ft = &fonts[fi];
    int w = 0;
    for (; *s; s++) {
        int g = (unsigned char)*s - 32;
        if (g < 0 || g >= ft->count) g = '?' - 32;
        w += ft->adv[g];
    }
    return w;
}

/* optional drop shadow under every string (scenes: text over a picture); 0 = off, else offset in px */
static int g_tsh, g_tsh_in;

/* draws text starting at x with its baseline at y; returns x after the text */
static int text(int fi, int x, int y, uint32_t c, const char *s) {
    if (g_tsh && !g_tsh_in) { g_tsh_in = 1; text(fi, x + g_tsh, y + g_tsh, 0x000000, s); g_tsh_in = 0; }
    Font *ft = &fonts[fi];
    y -= ft->ascent;
#ifdef PCMON_QA
    int ix0 = 1 << 29, iy0 = 1 << 29, ix1 = -(1 << 29), iy1 = -(1 << 29), clipped = 0;
    const char *s0 = s;
#endif
    for (; *s; s++) {
        int g = (unsigned char)*s - 32;
        if (g < 0 || g >= ft->count) g = '?' - 32;
        int bw = ft->bw[g];
        const uint8_t *src = ft->px[g];
        for (int j = 0; j < ft->height; j++) {
            int py = y + j;
            for (int i = 0; i < bw; i++) {
                unsigned a = src[j * bw + i];
                int px = x - FPAD + i;
                if (!a) continue;
#ifdef PCMON_QA
                if (qa_on && a >= 48) {                 /* measure actual ink, even out of bounds */
                    if (px < ix0) ix0 = px;
                    if (px > ix1) ix1 = px;
                    if (py < iy0) iy0 = py;
                    if (py > iy1) iy1 = py;
                    if (px < 0 || px >= W || py < 0 || py >= H) clipped = 1;
                }
#endif
                if (px < 0 || px >= W || py < 0 || py >= H) continue;
                uint32_t *p = bb + (size_t)py * W + px;
                *p = mix(*p, c, a);
            }
        }
        x += ft->adv[g];
    }
#ifdef PCMON_QA
    if (qa_on && ix1 >= ix0) { qa_log(0, ix0, iy0, ix1, iy1, s0); if (clipped) qa_clip++; }
#endif
    return x;
}

static void text_r(int fi, int xr, int y, uint32_t c, const char *s) { text(fi, xr - text_w(fi, s), y, c, s); }
static void text_c(int fi, int xc, int y, uint32_t c, const char *s) { text(fi, xc - text_w(fi, s) / 2, y, c, s); }

/* truncate s (in place copy) so it fits maxw */
static void fit(int fi, char *s, int maxw) {
    size_t n = strlen(s);
    while (n > 0 && text_w(fi, s) > maxw) s[--n] = 0;
}

static const char *fmt(const char *f, ...) {
    static char bufs[8][96];
    static int k;
    char *b = bufs[k++ & 7];
    va_list ap; va_start(ap, f); vsnprintf(b, 96, f, ap); va_end(ap);
    return b;
}

/* ---------- data ---------- */
#define MAXFAN 6
#define MAXMETER 4
typedef struct { char name[8]; float used, total; } Disk;
typedef struct { char name[20]; float rpm; } Fan;
typedef struct { char name[20]; float used; long reset_min; } Meter;   /* a Claude usage window */
#define MAXXROW 5
typedef struct { char label[20], val[24]; } XRow;                      /* one label/value row of the custom block */
typedef struct {
    char host[32], clock[12], cpun[64], gpun[64], cplan[24], cnote[40];
    float cpu, cpuf, cput, ram_u, ram_t;
    float cpuw, sysw;                        /* watts: CPU package (measured); whole PC at the wall (the PC's own ESTIMATE) */
    /* custom block: filled by the PC from the user's own source - a title, one big number, a few rows */
    char xtitle[20], xsub[28], xunit[8], xnote[44];
    double xval; int xhave, xdec, xubefore;
    XRow xrow[MAXXROW]; int nxrow;
    float gpu, gput, gpuw, gpufan, vram_u, vram_t;
    float pump, wtemp, flow;                 /* liquid cooling: rpm, coolant C, l/h */
    double dn, up;
    long uptime;
    int threads;
    Disk disks[MAXDISK];
    int ndisk;
    Fan fans[MAXFAN];
    int nfan;
    Meter meters[MAXMETER];
    int nmeter;
    int cmd_theme, cmd_page;                 /* optional remote selection from the PC, -1 = none */
    char mtitle[64], martist[48], mapp[24];  /* current media session on the PC ("" = nothing playing) */
    float mpos, mdur; int mplay;
    int sample;                              /* 1 = the PC is sending demonstration values, not this machine's sensors */
} Stats;

static Stats st;
static int cur_theme, cur_page;
static int last_cmd_theme = -1, last_cmd_page = -1;
/* Brick LEDs (optional, from the PC): "led=RRGGBB" one colour while the display is open, "ledfx=N" one of the LED
 * driver's own effects (1 linear, 2 breath, 3 sniff, 4 static, 5-7 blink), "ledms=N" the length of one effect cycle,
 * "ledb=0..100" brightness. Only the LED driver's own runtime files are written; nothing is stored, and what was
 * there before is put back on exit. */
typedef struct { long rgb; int fx, ms, bright; } LedAsk;       /* rgb < 0 = hands off; bright < 0 = leave brightness */
static LedAsk g_led_want = { -1, 4, 1000, -1 }, g_led_frame = { -1, 4, 1000, -1 };   /* frame: what the frame being read asks for */
static int g_led_saved;
static const char *LED_Z[5] = { "lr", "m", "f1", "f2", "rear" };
static const char *LED_SCALE[4] = { "max_scale", "max_scale_lr", "max_scale_f1f2", "max_scale_rear" };
static char led_old[5][4][24], led_old_scale[4][24];
static int led_rdp(const char *p, char *out, size_t n) {
    FILE *f = fopen(p, "r"); out[0] = 0;
    if (!f) return 0;
    if (!fgets(out, (int)n, f)) out[0] = 0;
    fclose(f);
    out[strcspn(out, " \r\n")] = 0;
    return out[0] != 0;
}
static void led_wrp(const char *p, const char *v) {
    FILE *f = fopen(p, "w");
    if (!f) return;
    fputs(v, f); fclose(f);
}
static int led_rd(const char *name, const char *z, char *out, size_t n) {
    char p[96]; snprintf(p, sizeof p, "/sys/class/led_anim/%s_%s", name, z);
    return led_rdp(p, out, n);
}
static void led_wr(const char *name, const char *z, const char *v) {
    char p[96]; snprintf(p, sizeof p, "/sys/class/led_anim/%s_%s", name, z);
    led_wrp(p, v);
}
static int led_rds(int i, char *out, size_t n) { char p[96]; snprintf(p, sizeof p, "/sys/class/led_anim/%s", LED_SCALE[i]); return led_rdp(p, out, n); }
static void led_wrs(int i, const char *v) { char p[96]; snprintf(p, sizeof p, "/sys/class/led_anim/%s", LED_SCALE[i]); led_wrp(p, v); }
static void led_restore(void) {
    if (!g_led_saved) return;
    for (int i = 0; i < 4; i++) if (led_old_scale[i][0]) led_wrs(i, led_old_scale[i]);   /* before the effects: they are restarted below */
    for (int i = 0; i < 5; i++) {
        char v[32];
        if (!led_old[i][0][0]) continue;
        snprintf(v, sizeof v, "%s ", led_old[i][1]); led_wr("effect_rgb_hex", LED_Z[i], v);
        if (led_old[i][3][0]) led_wr("effect_duration", LED_Z[i], led_old[i][3]);
        if (led_old[i][2][0]) led_wr("effect_cycles", LED_Z[i], led_old[i][2]);
        led_wr("effect", LED_Z[i], led_old[i][0]);
    }
    g_led_saved = 0;
}
/* called about once a second: writes only when the LEDs are not already what was asked for (the battery monitor repaints them) */
static void led_tick(void) {
    if (g_led_want.rgb < 0) { led_restore(); return; }
    char want[8], fxw[8], msw[12], brw[8];
    snprintf(want, sizeof want, "%06lX", (unsigned long)g_led_want.rgb & 0xffffff);
    snprintf(fxw, sizeof fxw, "%d", g_led_want.fx);
    snprintf(msw, sizeof msw, "%d", g_led_want.ms);
    snprintf(brw, sizeof brw, "%d", g_led_want.bright);
    /* The driver takes a new brightness only when an effect is started: a steady colour is painted once and keeps
     * the brightness it was painted with. So after any brightness write, and the first time, every zone is restarted. */
    int restart = 0;
    if (!g_led_saved) {
        int any = 0;
        for (int i = 0; i < 5; i++) {
            any |= led_rd("effect", LED_Z[i], led_old[i][0], sizeof led_old[i][0]);
            led_rd("effect_rgb_hex", LED_Z[i], led_old[i][1], sizeof led_old[i][1]);
            led_rd("effect_cycles", LED_Z[i], led_old[i][2], sizeof led_old[i][2]);
            led_rd("effect_duration", LED_Z[i], led_old[i][3], sizeof led_old[i][3]);
        }
        if (!any) return;                                /* no LED driver here (PC preview, other device) */
        for (int i = 0; i < 4; i++) led_rds(i, led_old_scale[i], sizeof led_old_scale[i]);
        g_led_saved = 1; restart = 1;
    }
    for (int i = 0; i < 4; i++) {
        char cur[24];
        const char *to = g_led_want.bright >= 0 ? brw : led_old_scale[i];      /* brightness no longer asked for: back to what it was */
        if (!to[0] || !led_rds(i, cur, sizeof cur) || !strcmp(cur, to)) continue;
        led_wrs(i, to); restart = 1;
    }
    for (int i = 0; i < 5; i++) {
        char fx[24], rgb[24], ms[24], v[16];
        if (!led_rd("effect", LED_Z[i], fx, sizeof fx)) continue;
        led_rd("effect_rgb_hex", LED_Z[i], rgb, sizeof rgb);
        led_rd("effect_duration", LED_Z[i], ms, sizeof ms);
        if (!restart && !strcmp(fx, fxw) && !strcasecmp(rgb, want) && (g_led_want.fx == 4 || !strcmp(ms, msw))) continue;
        snprintf(v, sizeof v, "%s ", want); led_wr("effect_rgb_hex", LED_Z[i], v);
        led_wr("effect_duration", LED_Z[i], msw);
        led_wr("effect_cycles", LED_Z[i], "-1");
        led_wr("effect", LED_Z[i], fxw);                 /* writing the effect starts it */
    }
}
/* "bye=N" from the PC: Windows is shutting down. A countdown of N seconds runs, then the display closes.
   usb: is USB power present (1 / 0; -1 = not known, as in the PC preview). */
static double g_bye_at, g_bye_len;         /* monotonic start and length in seconds; length 0 = no countdown */
static int g_usb = -1;
static double mono_now(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec + t.tv_nsec / 1e9; }
static int theme_hold;                     /* a Studio theme chose its own colours: the PC's first remote selection must not replace them */
#define NPAGE 2
static float h_cpu[HIST], h_gpu[HIST], h_ram[HIST], h_pump[HIST], h_wtemp[HIST];
static int h_len;
static int have_data;
static struct timespec last_frame;
static double sample_dt = 1.0;

static float clampf(float v, float lo, float hi) { return v != v ? lo : (v < lo ? lo : (v > hi ? hi : v)); }

static void scopy(char *dst, size_t n, const char *src) {
    size_t i = 0;
    for (; src[i] && i + 1 < n; i++) {
        unsigned char ch = (unsigned char)src[i];
        dst[i] = ch == '_' ? ' ' : ((ch < 32 || ch > 126) ? '?' : (char)ch);
    }
    dst[i] = 0;
}

static void push(float *h, float v) {
    memmove(h, h + 1, sizeof(float) * (HIST - 1));
    h[HIST - 1] = v;
}

/* one frame = one line of space separated key=value tokens. Only parsing, nothing is executed. */
static void parse_line(char *line) {
    Stats n;
    memset(&n, 0, sizeof n);
    n.gpu = -1; n.gput = -1; n.gpuw = -1; n.gpufan = -1; n.cput = -1; n.cpuw = -1; n.sysw = -1;
    n.pump = -1; n.wtemp = -1; n.flow = -1; n.cmd_theme = -1; n.cmd_page = -1; g_led_frame.rgb = -1; g_led_frame.fx = 4; g_led_frame.ms = 1000; g_led_frame.bright = -1;
    int ok = 0, bye = 0;
    char *save = NULL;
    for (char *tok = strtok_r(line, " \r\n", &save); tok; tok = strtok_r(NULL, " \r\n", &save)) {
        if (!strcmp(tok, "pcmon1")) { ok = 1; continue; }
        char *eq = strchr(tok, '=');
        if (!eq) continue;
        *eq = 0;
        const char *k = tok, *v = eq + 1;
        if (!strcmp(k, "host")) scopy(n.host, sizeof n.host, v);
        else if (!strcmp(k, "time")) scopy(n.clock, sizeof n.clock, v);
        else if (!strcmp(k, "mt")) scopy(n.mtitle, sizeof n.mtitle, v);
        else if (!strcmp(k, "ma")) scopy(n.martist, sizeof n.martist, v);
        else if (!strcmp(k, "mapp")) scopy(n.mapp, sizeof n.mapp, v);
        else if (!strcmp(k, "mpos")) n.mpos = clampf(strtof(v, NULL), 0, 360000);
        else if (!strcmp(k, "mdur")) n.mdur = clampf(strtof(v, NULL), 0, 360000);
        else if (!strcmp(k, "mplay")) n.mplay = v[0] == '1';
        else if (!strcmp(k, "sample")) n.sample = v[0] == '1';
        else if (!strcmp(k, "cpun")) scopy(n.cpun, sizeof n.cpun, v);
        else if (!strcmp(k, "gpun")) scopy(n.gpun, sizeof n.gpun, v);
        else if (!strcmp(k, "cpu")) n.cpu = clampf(strtof(v, NULL), 0, 100);
        else if (!strcmp(k, "cpuf")) n.cpuf = clampf(strtof(v, NULL), 0, 99);
        else if (!strcmp(k, "thr")) n.threads = (int)clampf(strtof(v, NULL), 0, 4096);
        else if (!strcmp(k, "ramu")) n.ram_u = clampf(strtof(v, NULL), 0, 99999);
        else if (!strcmp(k, "ramt")) n.ram_t = clampf(strtof(v, NULL), 0, 99999);
        else if (!strcmp(k, "gpu")) n.gpu = clampf(strtof(v, NULL), -1, 100);
        else if (!strcmp(k, "gput")) n.gput = clampf(strtof(v, NULL), -1, 200);
        else if (!strcmp(k, "gpuw")) n.gpuw = clampf(strtof(v, NULL), -1, 9999);
        else if (!strcmp(k, "cpuw")) n.cpuw = clampf(strtof(v, NULL), -1, 9999);
        else if (!strcmp(k, "sysw")) n.sysw = clampf(strtof(v, NULL), -1, 9999);
        else if (!strcmp(k, "xt")) scopy(n.xtitle, sizeof n.xtitle, v);
        else if (!strcmp(k, "xs")) scopy(n.xsub, sizeof n.xsub, v);
        else if (!strcmp(k, "xu")) scopy(n.xunit, sizeof n.xunit, v);
        else if (!strcmp(k, "xn")) scopy(n.xnote, sizeof n.xnote, v);
        else if (!strcmp(k, "xv")) { double x = strtod(v, NULL); n.xval = x != x ? 0 : x < -99999999.0 ? -99999999.0 : x > 99999999.0 ? 99999999.0 : x; n.xhave = 1; }
        else if (!strcmp(k, "xd")) n.xdec = (int)clampf(strtof(v, NULL), 0, 2);
        else if (!strcmp(k, "xb")) n.xubefore = v[0] == '1';
        else if (!strcmp(k, "xr") && n.nxrow < MAXXROW) {
            /* xr=LABEL:value (the value is text the PC has already formatted) */
            char tmp[64];
            snprintf(tmp, sizeof tmp, "%s", v);
            char *c1 = strchr(tmp, ':');
            if (c1 && c1 != tmp && c1[1]) {
                *c1 = 0;
                XRow *r = &n.xrow[n.nxrow++];
                scopy(r->label, sizeof r->label, tmp);
                scopy(r->val, sizeof r->val, c1 + 1);
            }
        }
        else if (!strcmp(k, "vramu")) n.vram_u = clampf(strtof(v, NULL), 0, 9999);
        else if (!strcmp(k, "vramt")) n.vram_t = clampf(strtof(v, NULL), 0, 9999);
        else if (!strcmp(k, "dn")) n.dn = clampf(strtof(v, NULL), 0, 1e12f);
        else if (!strcmp(k, "up")) n.up = clampf(strtof(v, NULL), 0, 1e12f);
        else if (!strcmp(k, "upt")) n.uptime = (long)clampf(strtof(v, NULL), 0, 4e9f);
        else if (!strcmp(k, "cput")) n.cput = clampf(strtof(v, NULL), -1, 200);
        else if (!strcmp(k, "gpufan")) n.gpufan = clampf(strtof(v, NULL), -1, 100);
        else if (!strcmp(k, "pump")) n.pump = clampf(strtof(v, NULL), -1, 99999);
        else if (!strcmp(k, "wtemp")) n.wtemp = clampf(strtof(v, NULL), -1, 200);
        else if (!strcmp(k, "flow")) n.flow = clampf(strtof(v, NULL), -1, 9999);
        else if (!strcmp(k, "cplan")) scopy(n.cplan, sizeof n.cplan, v);
        else if (!strcmp(k, "cnote")) scopy(n.cnote, sizeof n.cnote, v);
        else if (!strcmp(k, "theme")) n.cmd_theme = (int)clampf(strtof(v, NULL), -1, NTHEME - 1);
        else if (!strcmp(k, "page")) n.cmd_page = (int)clampf(strtof(v, NULL), -1, NPAGE - 1);
        else if (!strcmp(k, "rmotion")) g_reduce_motion = v[0] == '1';
        else if (!strcmp(k, "go")) { int sq = -1, ix = -1; if (sscanf(v, "%d:%d", &sq, &ix) == 2 && sq >= 0 && sq != g_go_seq && ix >= 0 && ix < 8) { g_go_seq = sq; g_go_want = ix; } }
        else if (!strcmp(k, "led")) g_led_frame.rgb = strlen(v) == 6 && strspn(v, "0123456789abcdefABCDEF") == 6 ? (long)strtoul(v, NULL, 16) : -1;
        else if (!strcmp(k, "bye")) { int x = atoi(v); if (x >= 1 && x <= 30) bye = x; }
        else if (!strcmp(k, "ledfx")) { int x = atoi(v); if (x >= 1 && x <= 7) g_led_frame.fx = x; }
        else if (!strcmp(k, "ledms")) { int x = atoi(v); if (x >= 200 && x <= 10000) g_led_frame.ms = x; }
        else if (!strcmp(k, "ledb")) { int x = atoi(v); if (x >= 0 && x <= 100 && strspn(v, "0123456789") == strlen(v)) g_led_frame.bright = x; }
        else if (!strcmp(k, "wall")) g_wall_on = v[0] != '0';
        else if (!strcmp(k, "logo")) g_logo_on = v[0] != '0';
        else if (!strcmp(k, "logofx")) g_logo_fx = (int)clampf(strtof(v, NULL), 0, 2);
        else if (!strcmp(k, "logox")) g_logo_x = (int)clampf(strtof(v, NULL), -1, W);
        else if (!strcmp(k, "logoy")) g_logo_y = (int)clampf(strtof(v, NULL), -1, H);
        else if (!strcmp(k, "fan") && n.nfan < MAXFAN) {
            /* fan=Name:rpm */
            char tmp[64];
            snprintf(tmp, sizeof tmp, "%s", v);
            char *c1 = strrchr(tmp, ':');
            if (c1) {
                *c1 = 0;
                Fan *f = &n.fans[n.nfan++];
                scopy(f->name, sizeof f->name, tmp);
                f->rpm = clampf(strtof(c1 + 1, NULL), 0, 99999);
            }
        }
        else if (!strcmp(k, "meter") && n.nmeter < MAXMETER) {
            /* meter=Name:usedPercent:minutesUntilReset (minutes -1 = unknown) */
            char tmp[64];
            snprintf(tmp, sizeof tmp, "%s", v);
            char *c1 = strchr(tmp, ':'), *c2 = c1 ? strchr(c1 + 1, ':') : NULL;
            if (c1 && c2) {
                *c1 = 0; *c2 = 0;
                Meter *m = &n.meters[n.nmeter++];
                scopy(m->name, sizeof m->name, tmp);
                m->used = clampf(strtof(c1 + 1, NULL), 0, 100);
                m->reset_min = (long)clampf(strtof(c2 + 1, NULL), -1, 1e6f);
            }
        }
        else if (!strcmp(k, "disk") && n.ndisk < MAXDISK) {
            /* disk=C:used:total (GB) */
            char tmp[64];
            snprintf(tmp, sizeof tmp, "%s", v);
            char *c1 = strchr(tmp, ':'), *c2 = c1 ? strchr(c1 + 1, ':') : NULL;
            if (c1 && c2) {
                *c1 = 0; *c2 = 0;
                Disk *d = &n.disks[n.ndisk++];
                scopy(d->name, sizeof d->name, tmp);
                d->used = clampf(strtof(c1 + 1, NULL), 0, 1e7f);
                d->total = clampf(strtof(c2 + 1, NULL), 0, 1e7f);
            }
        }
    }
    if (!ok) return;
    if (bye) { if (g_bye_len <= 0) { g_bye_at = mono_now(); g_bye_len = bye; } return; }   /* a goodbye carries no readings */
    if (g_bye_len > 0 && mono_now() - g_bye_at > 1.5) g_bye_len = 0;                       /* the PC is still sending: the shutdown was called off */
    st = n;
    g_led_want = g_led_frame;
    /* a remote selection is applied once per change, so the buttons keep working afterwards */
    if (st.cmd_theme >= 0 && st.cmd_theme != last_cmd_theme && !(theme_hold && last_cmd_theme < 0)) { cur_theme = st.cmd_theme; th = &themes[cur_theme]; }
    theme_hold = 0;
    if (st.cmd_page >= 0 && st.cmd_page != last_cmd_page) cur_page = st.cmd_page;
    last_cmd_theme = st.cmd_theme; last_cmd_page = st.cmd_page;
    push(h_cpu, st.cpu);
    push(h_gpu, st.gpu < 0 ? 0 : st.gpu);
    push(h_ram, st.ram_t > 0 ? clampf(st.ram_u / st.ram_t * 100, 0, 100) : 0);
    push(h_pump, st.pump < 0 ? 0 : st.pump);
    push(h_wtemp, st.wtemp < 0 ? 0 : st.wtemp);
    if (h_len < HIST) h_len++;
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    if (have_data) {
        /* how far apart the samples arrive: the graphs scroll one step over exactly this long */
        double dt = (now.tv_sec - last_frame.tv_sec) + (now.tv_nsec - last_frame.tv_nsec) / 1e9;
        sample_dt = dt < 0.2 ? 0.2 : (dt > 5 ? 5 : dt);
    }
    have_data = 1;
    last_frame = now;
}

/* ---------- animation ----------
   Numbers and bars glide to each new value instead of jumping; graphs scroll continuously
   between samples. Every animated quantity has a slot that eases toward its target. */
enum { A_CPU, A_GPU, A_RAM, A_RAMU, A_VRAM, A_CPUF, A_GPUW, A_PUMP, A_WTEMP, A_CUSTOM, A_SYSW, A_DISK, A_METER = A_DISK + MAXDISK, A_COUNT = A_METER + MAXMETER };
static float a_cur[A_COUNT];
static float a_k = 1;          /* easing factor for this frame, from the frame time */
static int a_busy;             /* something is still moving: keep the frame rate high */
static double g_time;          /* seconds, for pulsing effects */
static float g_dt;             /* seconds since the previous frame */
static float g_scroll = 1;     /* 0..1 progress from the previous sample to the newest */

static int a_snap;             /* frames left in which values appear at their real reading at once (screen change) */
static float ez(int slot, float target) {
    if (target < 0) { a_cur[slot] = 0; return target; }       /* "not available" is shown as is */
    if (a_snap > 0) { a_cur[slot] = target; return target; }
    float d = target - a_cur[slot];
    float eps = target > 500 ? 1.0f : 0.02f;
    if (d > -eps && d < eps) { a_cur[slot] = target; return target; }
    a_cur[slot] += d * a_k;
    a_busy = 1;
    return a_cur[slot];
}
static void anim_reset(void) { memset(a_cur, 0, sizeof a_cur); }   /* values count up again */

/* background layer: a preprocessed wallpaper blitted straight (plus a scrim so telemetry stays
   readable over any image), or the solid theme background when no wallpaper is loaded */
static void draw_bg(void) {
    if (g_under) return;
    if (g_wall && g_wall_on) {
        memcpy(bb, g_wall, sizeof(uint32_t) * W * H);
        rect(0, 0, W, H, 0x000000, 150);
    } else {
        rect(0, 0, W, H, C_BG, 255);
    }
}

/* ---------- UI ---------- */
static uint32_t heat(float pct, uint32_t normal) { return pct >= 90 ? C_HOT : normal; }
/* One rule for "this reading is in its danger zone", used by every block and every Studio widget, so a number
   turns red at the same point wherever it is shown: processor 90 C, graphics 85 C, coolant 45 C, and 90 % for
   load, memory, graphics memory. Power, speeds and rates have no danger zone. */
static int hot_reading(const char *id, float v) {
    if (v < 0) return 0;
    if (!strcmp(id, "cput")) return v >= 90;
    if (!strcmp(id, "gput")) return v >= 85;
    if (!strcmp(id, "wtemp")) return v >= 45;
    if (!strcmp(id, "cpu") || !strcmp(id, "gpu") || !strcmp(id, "ram") || !strcmp(id, "vram")) return v >= 90;
    return 0;
}

static void graph(int x, int y, int w, int h, const float *hist, uint32_t c, float lo, float hi) {
    rrect(x, y, w, h, 8, C_WELL);
    for (int i = 1; i < 4; i++) rect(x + 4, y + h * i / 4, w - 8, 1, C_TRACK, 140);
    if (h_len < 2) return;
    int n = h_len, prev = -1;
    const float *v = hist + (HIST - n);
    int gx = x + 4, gw = w - 8, gy = y + 4, gh = h - 8;
    for (int i = 0; i < gw; i++) {
        /* newest sample slides in from the right edge as g_scroll goes 0 -> 1 */
        float pos = (float)(HIST - 1) * i / (gw - 1) - (HIST - n) + (g_scroll - 1);
        if (pos < 0) continue;
        int i0 = (int)pos;
        float fr = pos - i0;
        float val = i0 + 1 < n ? v[i0] * (1 - fr) + v[i0 + 1] * fr : v[n - 1];
        int py = gy + gh - 1 - (int)(clampf((val - lo) / (hi - lo), 0, 1) * (gh - 1) + 0.5f);
        rect(gx + i, py, 1, gy + gh - py, c, 48);
        int a = prev < 0 ? py : (prev < py ? prev : py), b = prev < 0 ? py : (prev > py ? prev : py);
        rect(gx + i, a - 1, 1, b - a + 3, c, 255);
        prev = py;
    }
}

/* Progress bar drawn as a row of slanted "hazard tape" stripes (/ / / /): lit stripes glow in the
   accent color with faint CRT scanlines, the remaining ones stay as dim track. */
static void bar(int x, int y, int w, int h, float pct, uint32_t c) {
    int sw = h * 6 / 10;                 /* stripe thickness */
    if (sw < 5) sw = 5;
    int gap = sw * 7 / 10;
    if (gap < 3) gap = 3;
    int slant = h * 8 / 10;              /* how far the top edge leans to the right */
    int pitch = sw + gap;
    int n = (w - slant + gap) / pitch;
    if (n < 1) n = 1;
    /* spread the stripes over the full width */
    float step = n > 1 ? (float)(w - slant - sw) / (n - 1) : 0;
    float f = clampf(pct, 0, 100) / 100.0f * n;
    int lit = (int)(f + 0.5f);
    if (pct > 0 && lit < 1) lit = 1;
    if (pct < 99.5f && lit >= n) lit = n - 1;        /* only a truly full bar shows all stripes */

    /* the leading lit stripe breathes slowly, so a bar reads as "live" */
    float ph = (float)(g_time - (long)(g_time / 1.6) * 1.6) / 1.6f;         /* 0..1 */
    float tri = ph < 0.5f ? ph * 2 : (1 - ph) * 2;                           /* 0..1..0 */
    unsigned lead = 110 + (unsigned)(tri * 145);

    for (int i = 0; i < n; i++) {
        int sx = x + (int)(i * step + 0.5f);
        int on = i < lit;
        unsigned top = (on && i == lit - 1 && lit < n) ? lead : 255;
        if (on)                                       /* soft glow behind a lit stripe */
            for (int j = -2; j < h + 2; j++) {
                int jj = j < 0 ? 0 : (j >= h ? h - 1 : j);
                rect(sx + (h - 1 - jj) * slant / h - 2, y + j, sw + 4, 1, c, 46 * top / 255);
            }
        for (int j = 0; j < h; j++) {
            int ox = (h - 1 - j) * slant / h;
            if (!on || top < 255) rect(sx + ox, y + j, sw, 1, C_TRACK, 255);
            if (on) rect(sx + ox, y + j, sw, 1, c, ((j & 1) ? 200 : 255) * top / 255);
        }
    }
}

#define CW 488
#define CH 330
#define PADX 20

static void card_h(int x, int y, int h, const char *title, uint32_t accent, const char *sub) {
    rrect(x, y, CW, h, 18, C_CARD);
    int tx = text(F_T, x + PADX, y + 44, accent, title);
    if (sub && *sub) {
        char b[64];
        snprintf(b, sizeof b, "%s", sub);
        fit(F_S, b, x + CW - PADX - tx - 16);
        text_r(F_S, x + CW - PADX, y + 42, C_DIM, b);
    }
}

static void card_base(int x, int y, const char *title, uint32_t accent, const char *sub) { card_h(x, y, CH, title, accent, sub); }

/* big percentage at the left of a card */
static void big_pct(int x, int y, float pct, uint32_t c) {
    int by = y + 172;
    if (pct < 0) { text(F_XL, x + PADX, by, C_DIM, "--"); return; }
    int nx = text(F_XL, x + PADX, by, heat(pct, C_TEXT), fmt("%d", (int)(pct + 0.5f)));
    text(F_L, nx + 8, by, c, "%");
}

static const char *speed(double bps) {
    if (bps >= 1048576000.0) return fmt("%.1f GB/s", bps / 1073741824.0);
    if (bps >= 104857600.0) return fmt("%.0f MB/s", bps / 1048576.0);
    if (bps >= 1048576.0) return fmt("%.1f MB/s", bps / 1048576.0);
    if (bps >= 1024.0) return fmt("%.0f KB/s", bps / 1024.0);
    return fmt("%.0f B/s", bps);
}

static const char *gb(float v) { return v >= 1000 ? fmt("%.1fT", v / 1024) : (v >= 100 ? fmt("%.0fG", v) : fmt("%.1fG", v)); }

static int g_hdr_power = 1;      /* 0 while the screen being drawn has its own POWER block: the header then leaves the figure to it */
static void sec_header(int hx, int hy, int hw, int live) {
    const char *hn = g_sec_label && *g_sec_label ? g_sec_label : (strcmp(LB("HOST"), "HOST") ? LB("HOST") : (st.host[0] ? st.host : "Brick Studio"));
    int x = text(F_T, hx, hy + 44, C_TEXT, hn);
    x += 18;
    if (live && st.sample) {                 /* demonstration values are never labelled LIVE */
        disc(x + 7, hy + 34, 7, C_DIM);
        text(F_S, x + 22, hy + 42, C_DIM, "SAMPLE DATA");
        text_r(th->layout == LAYOUT_PLANK ? F_M : F_C, hx + hw, hy + 47, C_TEXT, st.clock);
        return;
    }
    if (live) {
        /* a ring expands and fades out of the LIVE dot once a second */
        float ph = (float)(g_time - (long)g_time);
        int rr = 7 + (int)(ph * 7);
        for (int j = -rr; j <= rr; j++) {
            int dx = 0;
            while ((dx + 1) * (dx + 1) + j * j <= rr * rr) dx++;
            rect(x + 7 - dx, hy + 34 + j, 2 * dx + 1, 1, C_OK, (unsigned)((1 - ph) * 70));
        }
    }
    disc(x + 7, hy + 34, 7, live ? C_OK : C_NET);
    x = text(F_S, x + 22, hy + 42, live ? C_OK : C_NET, live ? "LIVE" : "NO SIGNAL");
    if (st.uptime > 0) {
        long d = st.uptime / 86400, hh = st.uptime % 86400 / 3600, mm = st.uptime % 3600 / 60;
        x = text(F_S, x + 20, hy + 42, C_DIM, d > 0 ? fmt("up %ldd %ldh", d, hh) : fmt("up %ldh %02ldm", hh, mm));
    }
    /* PLAN K uses the upright mono face for the clock; the LCD face stays on the cards themes */
    int cf = th->layout == LAYOUT_PLANK ? F_M : F_C;
    if (live && st.sysw >= 0 && g_hdr_power) {
        /* whole-PC power is not a reading: the PC adds an allowance to what it measures (CPU, GPU). "est" leads
           and is drawn exactly like the number, so the figure cannot be read without it. Shown only when it
           clears the clock. */
        const char *ws = fmt("est %d W", (int)(st.sysw + 0.5f));
        if (x + 28 + text_w(F_S, ws) + 28 <= hx + hw - text_w(cf, st.clock)) text(F_S, x + 28, hy + 42, C_TEXT, ws);
    }
    text_r(cf, hx + hw, hy + 47, C_TEXT, st.clock);
}
static void draw_header(int live) { int m = th->layout == LAYOUT_PLANK ? 40 : 20; sec_header(m, 0, W - 2 * m, live); }

/* footer: key hints, theme name, one dot per screen (scene) or page (built-in dashboard) */
static void sec_footer(int fx, int fy, int fw) {
    int n = g_nscr > 0 ? g_nscr : NPAGE, cur = g_nscr > 0 ? g_scr : cur_page;
    int x = text(F_S, fx, fy + 25, C_DIM, g_nscr > 0 ? (g_nscr > 1 ? "L/R screen   A color   B exit" : "A color   B exit") : "L/R page   A color   B exit");
    text(F_S, x + 28, fy + 25, th->cpu, th->name);
    if (n > 1)
        for (int i = 0; i < n; i++)
            disc(fx + fw - 8 - (n - 1 - i) * 24, fy + 17, 6, i == cur ? C_TEXT : C_TRACK);
}
static void draw_footer(void) { int m = th->layout == LAYOUT_PLANK ? 40 : 20; sec_footer(m, 736, W - 2 * m); }      /* PLAN K: one margin for frame and content */

static const char *until(long min) {
    if (min < 0) return "";
    if (min >= 2880) return fmt("resets in %ldd %ldh", min / 1440, min % 1440 / 60);
    if (min >= 60) return fmt("resets in %ldh %02ldm", min / 60, min % 60);
    return fmt("resets in %ldm", min);
}

/* one label/value row; returns the y of the next row */
__attribute__((unused))
static int row(int x, int y, const char *label, const char *value, uint32_t vc) {
    text(F_S, x + PADX, y + 28, C_DIM, label);
    text_r(F_M, x + CW - PADX, y + 30, vc, value);
    rect(x + PADX, y + 46, CW - 2 * PADX, 1, C_TRACK, 255);
#ifdef PCMON_QA
    qa_log(1, x + PADX, y + 46, x + CW - PADX, y + 46, "row-rule");
#endif
    return y + 54;
}

/* ---------- page 2: cooling + Claude, same 2x2 card layout as page 1 ---------- */

/* Spinning rotor: `blades` swept blades around a hub, rotated by `angle` (radians). */
static void rotor(int cx, int cy, int r, int blades, float angle, uint32_t c) {
    const float TAU = 6.2831853f;
    float hub = r * 0.26f, tip = r * 0.90f;
    for (int dy = -r; dy <= r; dy++) {
        int py = cy + dy;
        if (py < 0 || py >= H) continue;
        for (int dx = -r; dx <= r; dx++) {
            int px = cx + dx;
            if (px < 0 || px >= W) continue;
            float d = sqrtf((float)(dx * dx + dy * dy));
            uint32_t *p = bb + (size_t)py * W + px;
            if (d > r) continue;
            if (d >= r - 2.5f) { *p = mix(*p, C_TRACK, 255); continue; }        /* shroud ring */
            if (d <= hub) { *p = mix(*p, c, 255); continue; }                    /* hub */
            if (d > tip) continue;
            /* swept blade: the pattern twists with the radius */
            float a = atan2f((float)dy, (float)dx) - angle + (d / r) * 1.25f;
            float f = a * blades / TAU;
            f -= floorf(f);                                                      /* 0..1 across one blade pitch */
            float edge = 0.10f, on = 0.52f;
            float al = f < edge ? f / edge : (f < on ? 1 : (f < on + edge ? 1 - (f - on) / edge : 0));
            if (al > 0) *p = mix(*p, c, (unsigned)(al * 235));
        }
    }
}

static float spin[8];              /* accumulated angle per rotor */
/* advance and draw one rotor; rpm <= 0 means it stands still */
static void spinner(int slot, int cx, int cy, int r, int blades, float rpm, uint32_t c) {
    if (rpm > 0) {
        /* real speed would look frozen or backwards at 30 fps, so map it to 0.35 .. 2.2 turns/s */
        float tps = clampf(rpm / 1100.0f, 0.35f, 2.2f);
        spin[slot] += g_dt * tps * 6.2831853f;
        if (spin[slot] > 6283.0f) spin[slot] -= 6283.0f;
        a_busy = 1;                /* keep the frame rate up while something turns */
    }
    rotor(cx, cy, r, blades, spin[slot], rpm > 0 ? c : C_DIM);
}

/* big number with a small unit after it, like the percentages on page 1 */
static void big_num(int x, int y, const char *num, const char *unit, uint32_t nc, uint32_t uc) {
    int nx = text(F_XL, x + PADX, y + 172, nc, num);
    text(F_M, nx + 10, y + 172, uc, unit);
}

static void draw_pump(int x, int y) {
    card_base(x, y, LB("PUMP"), C_CPU, st.pump >= 0 ? "D5 Next" : NULL);
    if (st.pump >= 0) big_num(x, y, fmt("%d", (int)(ez(A_PUMP, st.pump) + 0.5f)), "rpm", C_TEXT, C_CPU);
    else text(F_XL, x + PADX, y + 172, C_DIM, "--");
    spinner(0, x + CW - PADX - 42, y + 102, 42, 6, st.pump, C_CPU);
    graph(x + 14, y + 196, CW - 28, CH - 196 - 14, h_pump, C_CPU, 0, 5000);
    if (st.pump < 0) text_c(F_S, x + CW / 2, y + 268, C_DIM, "D5 Next not visible on USB");
}

static void draw_coolant(int x, int y) {
    card_base(x, y, LB("COOLANT"), C_GPU, NULL);
    if (st.wtemp >= 0) big_num(x, y, fmt("%.1f", ez(A_WTEMP, st.wtemp)), "\x7f" "C", heat(st.wtemp >= 45 ? 100 : 0, C_TEXT), C_GPU);
    else text(F_XL, x + PADX, y + 172, C_DIM, "--");
    int rx = x + CW - PADX;
    /* the two temperatures the loop is cooling */
    text_r(F_S, rx - 96, y + 88, C_DIM, "CPU");
    text_r(F_M, rx, y + 90, st.cput >= 0 ? heat(st.cput >= 90 ? 100 : 0, C_TEXT) : C_DIM,
           st.cput >= 0 ? fmt("%d\x7f" "C", (int)(st.cput + 0.5f)) : "--");
    text_r(F_S, rx - 96, y + 128, C_DIM, "GPU");
    text_r(F_M, rx, y + 130, st.gput >= 0 ? heat(st.gput >= 85 ? 100 : 0, C_TEXT) : C_DIM,
           st.gput >= 0 ? fmt("%d\x7f" "C", (int)(st.gput + 0.5f)) : "--");
    if (st.flow >= 0) text_r(F_S, rx, y + 160, C_DIM, fmt("%.0f l/h", st.flow));
    graph(x + 14, y + 196, CW - 28, CH - 196 - 14, h_wtemp, C_GPU, 15, 50);
    if (st.wtemp < 0) text_c(F_S, x + CW / 2, y + 268, C_DIM, "no coolant sensor");
}

static void draw_fans(int x, int y) {
    card_base(x, y, LB("FANS"), C_RAM, NULL);
    int n = 0, ry = y + 62;
    /* GPU fan first (reported as a percentage), then every fan with an rpm reading */
    if (st.gpufan >= 0) {
        spinner(1, x + PADX + 24, ry + 30, 24, 9, st.gpufan * 30, C_RAM);
        text(F_S, x + PADX + 64, ry + 38, C_DIM, "GPU fan");
        text_r(F_M, x + CW - PADX, ry + 40, C_TEXT, st.gpufan < 0.5f ? "stopped" : fmt("%d %%", (int)(st.gpufan + 0.5f)));
        ry += 64; n++;
    }
    for (int i = 0; i < st.nfan && n < 4; i++, n++) {
        spinner(2 + i, x + PADX + 24, ry + 30, 24, 7, st.fans[i].rpm, C_RAM);
        text(F_S, x + PADX + 64, ry + 38, C_DIM, st.fans[i].name);
        text_r(F_M, x + CW - PADX, ry + 40, C_TEXT, fmt("%d rpm", (int)(st.fans[i].rpm + 0.5f)));
        ry += 64;
    }
    if (st.nfan == 0 && ry + 60 <= y + CH) {
        text(F_S, x + PADX, ry + 34, C_DIM, "Case / CPU fans need a sensor tool");
        text(F_S, x + PADX, ry + 62, C_DIM, "(LibreHardwareMonitor) running.");
    }
}

/* a short reason line that may be longer than its column: wrapped onto a second line, never off the edge */
static void note2(int x, int y, int w, int lh, const char *s) {
    char n1[64]; snprintf(n1, sizeof n1, "%s", s);
    if (text_w(F_S, n1) <= w) { text(F_S, x, y, C_DIM, n1); return; }
    size_t cut = strlen(n1);
    while (cut > 0 && (n1[cut] != ' ' || text_w(F_S, fmt("%.*s", (int)cut, n1)) > w)) cut--;
    if (cut == 0) { fit(F_S, n1, w); text(F_S, x, y, C_DIM, n1); return; }
    char n2[64]; snprintf(n2, sizeof n2, "%s", n1 + cut + 1); n1[cut] = 0; fit(F_S, n2, w);
    text(F_S, x, y, C_DIM, n1); text(F_S, x, y + lh, C_DIM, n2);
}

static void draw_claude(int x, int y) {
    card_base(x, y, LB("CLAUDE"), C_NET, st.cplan);
    if (st.nmeter == 0) {
        note2(x + PADX, y + 100, CW - 2 * PADX, 28, st.cnote[0] ? st.cnote : "No usage data yet");
        return;
    }
    int by = y + 50;
    for (int i = 0; i < st.nmeter && i < 2; i++) {
        Meter *m = &st.meters[i];
        float left = ez(A_METER + i, 100 - m->used);
        uint32_t c = left <= 10 ? C_HOT : C_NET;
        int nx = text(F_N, x + PADX, by + 74, left <= 10 ? C_HOT : C_TEXT, fmt("%d", (int)(left + 0.5f)));
        nx = text(F_M, nx + 6, by + 74, c, "%");
        text(F_S, nx + 10, by + 74, C_DIM, "left");
        text_r(F_S, x + CW - PADX, by + 44, C_TEXT, m->name);
        text_r(F_S, x + CW - PADX, by + 74, C_DIM, until(m->reset_min));
        bar(x + PADX, by + 88, CW - 2 * PADX, 22, left, c);
        by += 134;
    }
}

/* ---------- PLAN K / Industrial Precision layout (flat editorial) ---------- */
#define PK_M 40                                  /* side margin: generous negative space */

static void pk_rule(int x, int y, int w) {
    rect(x, y, w, 2, C_RULE, 255);
#ifdef PCMON_QA
    qa_log(1, x, y, x + w - 1, y + 1, "rule");
#endif
}

/* a compact "LABEL ........ value" secondary row within a hero column */
static void pk_secondary(int x, int w, int y, const char *label, const char *val, uint32_t vc) {
    text(F_S, x, y, C_DIM, label);
    text_r(F_M, x + w, y, vc, val);            /* label and value share one baseline */
}

/* shortens s in place to fit maxw, ending it in "..." so a clamp never reads as the real text;
   returns how many of its own characters are left (0 = nothing fits) */
static int fit_dots(int fi, char *s, size_t cap, int maxw) {
    if (text_w(fi, s) <= maxw) return (int)strlen(s);
    int room = maxw - text_w(fi, "...");
    if (room <= 0) { s[0] = 0; return 0; }
    fit(fi, s, room);
    size_t n = strlen(s);
    while (n > 0 && s[n - 1] == ' ') s[--n] = 0;
    if (n == 0) { s[0] = 0; return 0; }
    if (n + 3 < cap) { s[n] = s[n + 1] = s[n + 2] = '.'; s[n + 3] = 0; }
    return (int)n;
}

/* right-aligned subtitle beside a heading, clamped to the room left of the column edge
   (long CPU/GPU aliases are ellipsised instead of colliding with the heading; a stub of under four
   letters says nothing, so then the subtitle is left out) */
static void pk_sub(int x, int w, int y, int headw, const char *s) {
    if (!s || !*s) return;
    char b[64];
    snprintf(b, sizeof b, "%s", s);
    if (fit_dots(F_S, b, sizeof b, w - headw - 16) < 4 && strlen(s) >= 4) return;
    text_r(F_S, x + w, y, C_DIM, b);
}

/* PLAN K vertical rhythm. Headings clear the divider above them by >=12 px of measured cap ink;
   the visual-QA harness (tools/visual-qa.ps1) asserts the >=8 px invariant on every render. */
#define PK_HDR_RULE 60                     /* rule under the header band */
#define PK_HEAD_Y   96                     /* hero heading baseline (clears PK_HDR_RULE) */
#define PK_P0_RULE  470                    /* page-0 lower-band divider (clears the sparklines) */
#define PK_P0_SEC   506                    /* page-0 lower-band heading baseline (clears PK_P0_RULE) */
#define PK_P1_RULE  374                    /* page-1 section divider (clears the hero rows) */
#define PK_P1_SEC   410                    /* page-1 section heading baseline (clears PK_P1_RULE) */

/* flat sparkline: faint baseline + trace with a soft fill, no card/well box */
static void spark(int x, int y, int w, int h, const float *hist, uint32_t c, float lo, float hi) {
    if (h_len < 2) return;                     /* no history yet: draw nothing rather than a line that reads as a divider */
    rect(x, y + h - 1, w, 1, C_TRACK, 160);
    int n = h_len, prev = -1;
    const float *v = hist + (HIST - n);
    for (int i = 0; i < w; i++) {
        float pos = (float)(HIST - 1) * i / (w - 1) - (HIST - n) + (g_scroll - 1);
        if (pos < 0) continue;
        int i0 = (int)pos; float fr = pos - i0;
        float val = i0 + 1 < n ? v[i0] * (1 - fr) + v[i0 + 1] * fr : v[n - 1];
        int py = y + h - 1 - (int)(clampf((val - lo) / (hi - lo), 0, 1) * (h - 1) + 0.5f);
        rect(x + i, py, 1, y + h - py, c, 34);
        int a = prev < 0 ? py : (prev < py ? prev : py), b = prev < 0 ? py : (prev > py ? prev : py);
        rect(x + i, a, 1, b - a + 2, c, 255);
        prev = py;
    }
}

/* big hero value + small accent unit, left-aligned at x */
static void pk_hero(int x, int by, float v, int decimals, const char *unit, uint32_t vc) {
    if (v < 0) { text(F_XL, x, by, C_DIM, "--"); return; }
    int nx = text(F_XL, x, by, vc, decimals ? fmt("%.1f", v) : fmt("%d", (int)(v + 0.5f)));
    if (unit) text(F_L, nx + 8, by, C_ACCENT, unit);
}

/* ---------- PLAN K sections ----------
   Every block of the PLAN K screens is a function of (x, y, w) with y = top of its box, so the same
   code draws the built-in dashboard (fixed positions below) and the editable scene layers that
   Brick Studio places freely (scene.inc, widget kind "sec"). One implementation, one look. */
static void sec_cpu(int x, int y, int w) {
    text(F_T, x, y + 30, C_TEXT, SL("CPU"));
    pk_sub(x, w, y + 30, text_w(F_T, SL("CPU")), st.cpun);
    pk_hero(x, y + 180, ez(A_CPU, st.cpu), 0, "%", heat(st.cpu, C_TEXT));
    int sy = y + 220, rows = 0;                /* three rows fit above the graph; a live reading outranks the thread count */
    if (st.cput >= 0)   { pk_secondary(x, w, sy, "TEMP",    fmt("%d\x7f" "C", (int)(st.cput + 0.5f)), heat(st.cput >= 90 ? 100 : 0, C_TEXT)); sy += 38; rows++; }
    if (st.cpuf > 0)    { pk_secondary(x, w, sy, "CLOCK",   fmt("%.2f GHz", st.cpuf), C_TEXT); sy += 38; rows++; }
    if (st.cpuw >= 0)   { pk_secondary(x, w, sy, "POWER",   fmt("%d W", (int)(st.cpuw + 0.5f)), C_TEXT); sy += 38; rows++; }
    if (st.threads > 0 && rows < 3) { pk_secondary(x, w, sy, "THREADS", fmt("%d", st.threads), C_DIM); }
    spark(x, y + 334, w, 58, h_cpu, C_CPU, 0, 100);
}

static void sec_gpu(int x, int y, int w) {
    text(F_T, x, y + 30, C_TEXT, SL("GPU"));
    pk_sub(x, w, y + 30, text_w(F_T, SL("GPU")), st.gpun);
    pk_hero(x, y + 180, ez(A_GPU, st.gpu), 0, "%", heat(st.gpu < 0 ? 0 : st.gpu, C_TEXT));
    int sy = y + 220;
    if (st.gput >= 0)   { pk_secondary(x, w, sy, "TEMP",  fmt("%d\x7f" "C", (int)(st.gput + 0.5f)), heat(st.gput >= 85 ? 100 : 0, C_TEXT)); sy += 38; }
    if (st.gpuw >= 0)   { pk_secondary(x, w, sy, "POWER", fmt("%d W", (int)(st.gpuw + 0.5f)), C_TEXT); sy += 38; }
    if (st.vram_t > 0)  { pk_secondary(x, w, sy, "VRAM",  fmt("%.1f/%.1f GB", st.vram_u, st.vram_t), heat(st.vram_u / st.vram_t * 100, C_TEXT)); }   /* a reading like the rows above it */
    spark(x, y + 334, w, 58, h_gpu, C_GPU, 0, 100);
}

static void sec_ram(int x, int y, int w) {
    text(F_T, x, y + 30, C_TEXT, SL("RAM"));
    float rp = ez(A_RAM, st.ram_t > 0 ? st.ram_u / st.ram_t * 100 : -1);
    if (st.ram_t > 0) text_r(F_M, x + w, y + 30, heat(rp, C_TEXT), fmt("%.1f / %.1f GB", ez(A_RAMU, st.ram_u), st.ram_t));   /* red with its bar */
    else text_r(F_M, x + w, y + 30, C_DIM, "--");
    bar(x, y + 74, w, 22, rp < 0 ? 0 : rp, heat(rp, C_RAM));      /* full memory warns like a full drive */
}

/* NET: each value carries its own direction arrow (down left, up right-aligned) */
static void sec_net(int x, int y, int w) {
    int ny = y + 30;
    int ex = text(F_T, x, ny, C_TEXT, SL("NET"));
    int ax = ex + 16 > x + 92 ? ex + 16 : x + 92;       /* a longer custom title pushes the readout right */
    char nb[28];
    snprintf(nb, sizeof nb, "%s", speed(st.dn)); fit(F_S, nb, 150);
    arrow(ax, ny - 12, 9, 1, C_NET);
    text(F_S, ax + 22, ny, C_TEXT, nb);
    snprintf(nb, sizeof nb, "%s", speed(st.up)); fit(F_S, nb, 150);
    int uw = text_w(F_S, nb);
    arrow(x + w - uw - 28, ny - 12, 9, 0, C_DIM);
    text_r(F_S, x + w, ny, C_TEXT, nb);
}

static void sec_drives(int x, int y, int w) {
    text(F_T, x, y + 30, C_TEXT, SL("DRIVES"));
    for (int i = 0; i < st.ndisk && i < 4; i++) {
        Disk *d = &st.disks[i];
        int dy = y + 76 + i * 42;
        float p = d->total > 0 ? d->used / d->total * 100 : 0;
        text(F_S, x, dy + 2, C_TEXT, d->name);
        bar(x + 36, dy - 13, w - 36 - 148, 18, ez(A_DISK + i, p), heat(p, C_NET));      /* centred on the row text */
        text_r(F_S, x + w, dy + 2, heat(p, C_DIM), fmt("%s/%s", gb(d->used), gb(d->total)));     /* red with its bar */
    }
    if (st.ndisk == 0) text(F_S, x, y + 78, C_DIM, "No drive data");
}

static void sec_pump(int x, int y, int w) {
    text(F_T, x, y + 30, C_TEXT, SL("PUMP"));
    if (st.pump >= 0) pk_sub(x, w, y + 30, text_w(F_T, SL("PUMP")), "D5 Next");
    pk_hero(x, y + 180, st.pump >= 0 ? ez(A_PUMP, st.pump) : -1, 0, "rpm", C_TEXT);
    spinner(0, x + w - 42, y + 96, 42, 6, st.pump, C_CPU);
    spark(x, y + 234, w, 54, h_pump, C_CPU, 0, 5000);
    if (st.pump < 0) text(F_S, x, y + 234, C_DIM, "D5 Next not visible on USB");
}

static void sec_coolant(int x, int y, int w) {
    text(F_T, x, y + 30, C_TEXT, SL("COOLANT"));
    pk_hero(x, y + 180, st.wtemp >= 0 ? ez(A_WTEMP, st.wtemp) : -1, 1, "\x7f" "C",
            st.wtemp >= 0 ? heat(st.wtemp >= 45 ? 100 : 0, C_TEXT) : C_DIM);
    int sy = y + 220;
    pk_secondary(x, w, sy, "CPU", st.cput >= 0 ? fmt("%d\x7f" "C", (int)(st.cput + 0.5f)) : "--",
                 st.cput >= 0 ? heat(st.cput >= 90 ? 100 : 0, C_TEXT) : C_DIM); sy += 38;
    pk_secondary(x, w, sy, "GPU", st.gput >= 0 ? fmt("%d\x7f" "C", (int)(st.gput + 0.5f)) : "--",
                 st.gput >= 0 ? heat(st.gput >= 85 ? 100 : 0, C_TEXT) : C_DIM); sy += 38;
    if (st.flow >= 0) pk_secondary(x, w, sy, "FLOW", fmt("%.0f l/h", st.flow), C_TEXT);
}

/* numbers right-align in one column, units in a fixed column to their right, so digits line up */
static void sec_fans(int x, int y, int w, int h) {
    int maxrows = (h - 76) / 42 + 1; if (maxrows < 1) maxrows = 1; if (maxrows > 7) maxrows = 7;   /* as many fans as the block has room for */
    text(F_T, x, y + 30, C_TEXT, SL("FANS"));
    int ry = y + 76, n = 0;
    if (st.gpufan >= 0) {
        spinner(1, x + 18, ry - 6, 16, 9, st.gpufan * 30, C_RAM);
        text(F_S, x + 46, ry, C_DIM, "GPU");
        if (st.gpufan < 0.5f) text_r(F_S, x + w, ry, C_DIM, "stopped");
        else { text_r(F_M, x + w - 48, ry, C_TEXT, fmt("%d", (int)(st.gpufan + 0.5f))); text(F_S, x + w - 42, ry, C_DIM, "%"); }
        ry += 42; n++;
    }
    for (int i = 0; i < st.nfan && n < maxrows; i++, n++) {
        char fn[20];
        spinner(2 + i, x + 18, ry - 6, 16, 7, st.fans[i].rpm, C_RAM);
        snprintf(fn, sizeof fn, "%s", st.fans[i].name); fit(F_S, fn, w - 170);
        text(F_S, x + 46, ry, C_DIM, fn);
        text_r(F_M, x + w - 48, ry, C_TEXT, fmt("%d", (int)(st.fans[i].rpm + 0.5f)));
        text(F_S, x + w - 42, ry, C_DIM, "rpm");
        ry += 42;
    }
    if (n == 0) { text(F_S, x, y + 78, C_DIM, "No fan sensors"); text(F_S, x, y + 108, C_DIM, "Needs full sensor access"); }
}

static void sec_claude(int x, int y, int w) {
    text(F_T, x, y + 30, C_TEXT, SL("CLAUDE"));
    pk_sub(x, w, y + 30, text_w(F_T, SL("CLAUDE")), st.cplan);
    if (st.nmeter == 0) {
        /* the reason text comes from the PC and may be longer than the column: wrap it onto a second line */
        note2(x, y + 78, w, 30, st.cnote[0] ? st.cnote : "No usage data");
        return;
    }
    int my = y + 76;
    for (int i = 0; i < st.nmeter && i < 2; i++) {
        Meter *m = &st.meters[i];
        float left = ez(A_METER + i, 100 - m->used);
        uint32_t c = left <= 10 ? C_HOT : C_ACCENT;   /* matcha fill contrasts on graphite; red when low */
        /* three lanes that cannot meet: name + remaining share on one baseline, the bar, then the reset time */
        text(F_S, x, my, C_DIM, m->name);
        text_r(F_M, x + w, my, c, fmt("%d%% left", (int)(left + 0.5f)));
        bar(x, my + 16, w, 18, left, c);
        text(F_S, x, my + 60, C_DIM, until(m->reset_min));
        my += 98;
    }
}


/* a number with thousands separators from 10,000 up ("1,234,568"): a long run of bare digits is easy to
   misread by a factor of ten */
static const char *grouped(double v, int dec) {
    char raw[48], out[64];
    snprintf(raw, sizeof raw, "%.*f", dec, v);
    if (v > -10000 && v < 10000) return fmt("%s", raw);
    const char *p = raw; int o = 0;
    if (*p == '-') out[o++] = *p++;
    int ints = (int)strcspn(p, ".");
    for (int i = 0; i < ints && o < 60; i++) { if (i > 0 && (ints - i) % 3 == 0) out[o++] = ','; out[o++] = p[i]; }
    snprintf(out + o, sizeof out - (size_t)o, "%s", p + ints);
    return fmt("%s", out);
}

/* A hero number that always fits its column, with a small accent word before it ("$", "est") and/or after it
   ("W", "rpm"). Decimals give way first, then the size steps down together with the words: the number is never
   cut off, because a cut number reads as a different number. */
static void pk_hero_fit(int x, int by, int w, double v, int dec, const char *pre, const char *unit, uint32_t vc) {
    static const int face[3] = { F_XL, F_N, F_M }, uface[3] = { F_L, F_T, F_S };
    int fi = 0, d = dec, pg = pre[0] && pre[1] ? 12 : 2;        /* a word needs air; a lone sign sits close */
    const char *num = grouped(v, d);
    for (;;) {
        int need = text_w(face[fi], num) + (pre[0] ? text_w(uface[fi], pre) + pg : 0) + (unit[0] ? 8 + text_w(uface[fi], unit) : 0);
        if (need <= w) break;
        if (d > 0) d--; else if (fi < 2) { fi++; d = dec; } else break;
        num = grouped(v, d);
    }
    int nx = x;
    if (pre[0]) nx = text(uface[fi], x, by, C_ACCENT, pre) + pg;
    nx = text(face[fi], nx, by, vc, num);
    if (unit[0]) text(uface[fi], nx + 8, by, C_ACCENT, unit);
}

/* POWER: what the PC draws. Processor and graphics are readings from the hardware. The whole-PC figure is the
   PC's own estimate (readings + an allowance, see Settings > Power in Brick Studio), so the word "est" stands in
   front of it and the part that is not measured is listed as such. With no estimate the big number is the sum
   of what is measured and the subtitle says which parts. */
static void sec_power(int x, int y, int w) {
    const char *title = SL("POWER");
    text(F_T, x, y + 30, C_TEXT, title);
    int tw = text_w(F_T, title), cpu = st.cpuw >= 0, gpu = st.gpuw >= 0;
    float meas = (cpu ? st.cpuw : 0) + (gpu ? st.gpuw : 0);
    if (!g_live || (!cpu && !gpu)) {
        pk_hero(x, y + 180, -1, 0, "", C_DIM);
        note2(x, y + 220, w, 30, g_live ? "No power readings - turn on full sensor access in Brick Studio" : "No signal");
        return;
    }
    if (st.sysw >= 0) {
        pk_sub(x, w, y + 30, tw, "whole PC");
        pk_hero_fit(x, y + 180, w, ez(A_SYSW, st.sysw), 0, "est", "W", C_TEXT);
    } else {
        pk_sub(x, w, y + 30, tw, cpu && gpu ? "CPU + GPU" : cpu ? "CPU only" : "GPU only");
        pk_hero_fit(x, y + 180, w, ez(A_SYSW, meas), 0, "", "W", C_TEXT);
    }
    int sy = y + 220;
    pk_secondary(x, w, sy, "CPU", cpu ? fmt("%d W", (int)(st.cpuw + 0.5f)) : "--", cpu ? C_TEXT : C_DIM); sy += 38;
    pk_secondary(x, w, sy, "GPU", gpu ? fmt("%d W", (int)(st.gpuw + 0.5f)) : "--", gpu ? C_TEXT : C_DIM); sy += 38;
    if (st.sysw >= 0 && st.sysw > meas) pk_secondary(x, w, sy, "OTHER, NOT MEASURED", fmt("%d W", (int)(st.sysw - meas + 0.5f)), C_DIM);
}

/* CUSTOM: a block the PC fills from the user's own source (a JSON address set up in Brick Studio): a title,
   one big number and a few label/value rows. The Brick draws only what arrives; with nothing sent it says so. */
static void sec_custom(int x, int y, int w, int h) {
    const char *title = SL(st.xtitle[0] ? st.xtitle : "CUSTOM");
    text(F_T, x, y + 30, C_TEXT, title);
    pk_sub(x, w, y + 30, text_w(F_T, title), st.xsub);
    if (!st.xhave && st.nxrow == 0) {
        pk_hero(x, y + 180, -1, 0, "", C_DIM);                    /* the same "no reading" block as the other screens */
        note2(x, y + 220, w, 30, st.xnote[0] ? st.xnote : (g_live ? "Not set up on the PC" : "No signal"));   /* starts on the first row's line */
        return;
    }
    /* the big number keeps as many decimals as the column has room for, then steps down a size together with
       its unit: it is never cut off, because a cut number reads as a different number. Small values glide to a
       new reading; the settled figure is always the exact value that arrived. */
    double v = st.xval;
    if (v >= 0 && v < 100000) { float e = ez(A_CUSTOM, (float)v); if (e != (float)v) v = e; }
    if (!st.xhave) pk_hero(x, y + 180, -1, 0, "", C_DIM);     /* rows arrived but the big number did not */
    else if (st.xubefore) pk_hero_fit(x, y + 180, w, v, st.xdec, st.xunit, "", C_TEXT);     /* "$12.34": the unit leads */
    else pk_hero_fit(x, y + 180, w, v, st.xdec, "", st.xunit, C_TEXT);
    int maxrows = (h - 220) / 38 + 1; if (maxrows < 0) maxrows = 0; if (maxrows > MAXXROW) maxrows = MAXXROW;
    for (int i = 0; i < st.nxrow && i < maxrows; i++) {
        /* the value keeps its room and the label gives way: a shortened label is still the same label,
           a shortened number is a different number. Anything that is shortened ends in "..." */
        char val[28], lab[24];
        snprintf(val, sizeof val, "%s", st.xrow[i].val); snprintf(lab, sizeof lab, "%s", st.xrow[i].label);
        fit_dots(F_M, val, sizeof val, w);
        fit_dots(F_S, lab, sizeof lab, w - text_w(F_M, val) - 16);
        pk_secondary(x, w, y + 220 + i * 38, lab, val, C_TEXT);
    }
}

/* NOW PLAYING: what Windows reports as the current media session. Nothing is invented: with no
   session the block says so, and the progress bar only appears when the player reports a length. */
static const char *mmss(float s) {
    int v = s < 0 ? 0 : (int)s;
    return v >= 3600 ? fmt("%d:%02d:%02d", v / 3600, v / 60 % 60, v % 60) : fmt("%d:%02d", v / 60, v % 60);
}
static void sec_media(int x, int y, int w, int h) {
    text(F_T, x, y + 30, C_TEXT, SL("NOW PLAYING"));
    if (st.mapp[0]) pk_sub(x, w, y + 30, text_w(F_T, SL("NOW PLAYING")), st.mapp);
    if (!st.mtitle[0]) {
        pk_hero(x, y + 180, -1, 0, "", C_DIM);                    /* the same "no reading" block as the other screens */
        text(F_S, x, y + 234, C_DIM, g_live ? "Nothing is playing on this PC" : "No signal");
        return;
    }
    /* the title is the hero: as large as fits on one line, then two lines of the medium face */
    char t[64]; snprintf(t, sizeof t, "%s", st.mtitle);
    int ty = y + 150;
    if (text_w(F_L, t) <= w) text(F_L, x, ty, C_TEXT, t);
    else {
        size_t n = strlen(t), cut = n;
        while (cut > 0 && text_w(F_T, fmt("%.*s", (int)cut, t)) > w) cut--;
        size_t brk = cut;
        while (brk > 0 && t[brk] != ' ' && cut < n) brk--;      /* break on a space when the text continues */
        if (brk == 0 || cut == n) brk = cut;
        text(F_T, x, brk < n ? ty - 40 : ty, C_TEXT, fmt("%.*s", (int)brk, t));
        if (brk < n) {
            char r2[64]; snprintf(r2, sizeof r2, "%s", t + brk + (t[brk] == ' ' ? 1 : 0));
            if (text_w(F_T, r2) > w) { fit(F_T, r2, w - text_w(F_T, "...")); size_t k = strlen(r2); if (k + 3 < sizeof r2) { r2[k] = r2[k + 1] = r2[k + 2] = '.'; r2[k + 3] = 0; } }
            text(F_T, x, ty, C_TEXT, r2);
        }
    }
    char a[48]; snprintf(a, sizeof a, "%s", st.martist); fit(F_S, a, w);
    text(F_S, x, ty + 46, C_ACCENT, a[0] ? a : "Unknown artist");      /* quieter than the title at every title size */
    /* transport sits directly under the artist; the free space stays at the bottom, as on the other screens */
    int by = ty + 206; if (by > y + h - 64) by = y + h - 64; if (by < ty + 96) by = ty + 96;
    if (st.mdur > 1) {
        float p = clampf(st.mpos / st.mdur * 100.0f, 0, 100);
        char el[16]; snprintf(el, sizeof el, "%s", mmss(st.mpos));
        if (by - (ty + 52) >= 150) {
            /* room for a hero: the elapsed time in the numeral face, like every other PLAN K block */
            int hy = by - 44, ew = text_w(F_N, el);
            text(F_N, x, hy, st.mplay ? C_TEXT : C_DIM, el);
            text(F_M, x + ew + 18, hy, C_DIM, fmt("/ %s", mmss(st.mdur)));
            text_r(F_S, x + w, by - 14, C_DIM, st.mplay ? "PLAYING" : "PAUSED");
            bar(x, by, w, 18, p, st.mplay ? C_ACCENT : C_DIM);
            text_r(F_S, x + w, by + 46, C_DIM, fmt("-%s", mmss(st.mdur - st.mpos)));
        } else {
            text(F_S, x, by - 14, C_DIM, st.mplay ? "PLAYING" : "PAUSED");
            bar(x, by, w, 18, p, st.mplay ? C_ACCENT : C_DIM);
            text(F_S, x, by + 46, C_TEXT, el);
            text_r(F_S, x + w, by + 46, C_DIM, mmss(st.mdur));
        }
    } else text(F_S, x, by - 14, C_DIM, st.mplay ? "PLAYING" : "PAUSED");
}

static void draw_plank_cooling(int lx, int rx, int cw) {
    sec_pump(lx, PK_HEAD_Y - 30, cw);
    sec_coolant(rx, PK_HEAD_Y - 30, cw);
    pk_rule(PK_M, PK_P1_RULE, W - 2 * PK_M);
    sec_fans(lx, PK_P1_SEC - 30, cw, 340);
    sec_claude(rx, PK_P1_SEC - 30, cw);
}

static void draw_plank(int live) {
    draw_bg();
    draw_header(live);
    pk_rule(PK_M, PK_HDR_RULE, W - 2 * PK_M);
    draw_footer();
    int gut = 80, cw = (W - 2 * PK_M - gut) / 2, lx = PK_M, rx = PK_M + cw + gut;

    if (cur_page == 1) { draw_plank_cooling(lx, rx, cw); return; }

    sec_cpu(lx, PK_HEAD_Y - 30, cw);
    sec_gpu(rx, PK_HEAD_Y - 30, cw);
    pk_rule(PK_M, PK_P0_RULE, W - 2 * PK_M);
    sec_ram(lx, PK_P0_SEC - 30, cw);
    sec_net(lx, PK_P0_SEC - 30 + 108, cw);
    sec_drives(rx, PK_P0_SEC - 30, cw);
}

static void draw_cards(int live) {
    draw_bg();
    draw_header(live);
    draw_footer();
    int x0 = 16, x1 = 16 + CW + 16, y0 = 64, y1 = 64 + CH + 14;
    int rx;
    if (cur_page == 1) { draw_pump(x0, y0); draw_coolant(x1, y0); draw_fans(x0, y1); draw_claude(x1, y1); return; }

    /* CPU */
    card_base(x0, y0, LB("CPU"), C_CPU, st.cpun);
    big_pct(x0, y0, ez(A_CPU, st.cpu), C_CPU);
    rx = x0 + CW - PADX;
    if (st.cput >= 0) {
        /* temperature on top, like the GPU card */
        text_r(F_M, rx, y0 + 88, heat(st.cput >= 90 ? 100 : 0, C_TEXT), fmt("%d\x7f" "C", (int)(st.cput + 0.5f)));
        if (st.cpuf > 0) text_r(F_M, rx, y0 + 126, C_TEXT, fmt("%.2f GHz", st.cpuf));
        if (st.threads > 0) text_r(F_S, rx, y0 + 158, C_DIM, fmt("%d threads", st.threads));
    } else {
        if (st.cpuf > 0) text_r(F_M, rx, y0 + 104, C_TEXT, fmt("%.2f GHz", st.cpuf));
        if (st.threads > 0) text_r(F_S, rx, y0 + 140, C_DIM, fmt("%d threads", st.threads));
    }
    graph(x0 + 14, y0 + 196, CW - 28, CH - 196 - 14, h_cpu, C_CPU, 0, 100);

    /* GPU */
    card_base(x1, y0, LB("GPU"), C_GPU, st.gpun);
    big_pct(x1, y0, ez(A_GPU, st.gpu), C_GPU);
    rx = x1 + CW - PADX;
    if (st.gput >= 0) text_r(F_M, rx, y0 + 88, heat(st.gput >= 85 ? 100 : 0, C_TEXT), fmt("%d\x7f" "C", (int)(st.gput + 0.5f)));
    if (st.gpuw >= 0) text_r(F_M, rx, y0 + 126, C_TEXT, fmt("%d W", (int)(st.gpuw + 0.5f)));
    if (st.vram_t > 0) {
        text_r(F_S, rx, y0 + 158, C_DIM, fmt("VRAM %.1f/%.1f GB", st.vram_u, st.vram_t));
        bar(rx - 208, y0 + 169, 208, 16, ez(A_VRAM, st.vram_u / st.vram_t * 100), C_GPU);
    }
    graph(x1 + 14, y0 + 196, CW - 28, CH - 196 - 14, h_gpu, C_GPU, 0, 100);

    /* RAM */
    float rp = ez(A_RAM, st.ram_t > 0 ? st.ram_u / st.ram_t * 100 : -1);
    card_base(x0, y1, LB("RAM"), C_RAM, NULL);
    big_pct(x0, y1, rp, C_RAM);
    rx = x0 + CW - PADX;
    text_r(F_M, rx, y1 + 104, C_TEXT, fmt("%.1f GB", ez(A_RAMU, st.ram_u)));
    text_r(F_S, rx, y1 + 140, C_DIM, fmt("of %.1f GB", st.ram_t));
    graph(x0 + 14, y1 + 196, CW - 28, CH - 196 - 14, h_ram, C_RAM, 0, 100);

    /* NET + DISK */
    card_base(x1, y1, LB("NET"), C_NET, NULL);
    /* two fixed columns so the numbers do not jump around: down | up */
    int nx = x1 + PADX + 84;
    arrow(nx, y1 + 26, 10, 1, C_NET);
    text(F_S, nx + 28, y1 + 42, C_TEXT, speed(st.dn));
    int ux = x1 + CW - PADX - text_w(F_S, speed(st.up));
    arrow(x1 + PADX + 266, y1 + 26, 10, 0, C_DIM);
    text(F_S, ux, y1 + 42, C_TEXT, speed(st.up));
    rect(x1 + PADX, y1 + 66, CW - 2 * PADX, 1, C_TRACK, 255);
#ifdef PCMON_QA
    qa_log(1, x1 + PADX, y1 + 66, x1 + CW - PADX, y1 + 66, "net-rule");
#endif
    for (int i = 0; i < st.ndisk; i++) {
        Disk *d = &st.disks[i];
        int ry = y1 + 80 + i * 49;
        float p = d->total > 0 ? d->used / d->total * 100 : 0;
        float pa = ez(A_DISK + i, p);
        text(F_M, x1 + PADX, ry + 30, C_TEXT, d->name);
        bar(x1 + PADX + 40, ry + 8, 236, 22, pa, heat(p, C_NET));
        text_r(F_S, x1 + CW - PADX, ry + 27, C_DIM, fmt("%s/%s", gb(d->used), gb(d->total)));
    }
}

/* effect overlay, composed on top of any layout (independent layer).
   All effects are cheap (line fills only), never strobe, and tone down under reduced motion. */
static void draw_fx(void) {
    const ThemeFx *fx = &theme_fx[cur_theme];

    if (fx->vignette) {
        /* edge darkening (CRT tube): four gradient bands, O(band) line fills, static */
        int band = 130, maxa = 52;
        for (int i = 0; i < band; i++) {
            unsigned a = (unsigned)(maxa * (band - i) / band);
            rect(0, i, W, 1, 0x000000, a);
            rect(0, H - 1 - i, W, 1, 0x000000, a);
            rect(i, 0, 1, H, 0x000000, a);
            rect(W - 1 - i, 0, 1, H, 0x000000, a);
        }
    }

    if (fx->scanlines) {
        /* darken every 3rd row: CRT raster, no strobing */
        unsigned a = g_reduce_motion ? 22 : 40;
        if (fx->flicker && !g_reduce_motion) {
            /* subtle 1 Hz breath on the raster, +/-8 alpha only (never a flash) */
            float ph = (float)(g_time - (long)g_time);
            a += (unsigned)(8 * (0.5f + 0.5f * sinf(ph * 6.2831853f)));
            a_busy = 1;
        }
        for (int y = 0; y < H; y += 3) rect(0, y, W, 1, 0x000000, a);
    }
}

/* ---------- logo layer (independent, alpha) + logo-targeted effects ---------- */
static void blit_logo(int ox, int oy, unsigned amul, int rm, int gm, int bm) {
    for (int y = 0; y < g_logo_h; y++) {
        int py = oy + y; if (py < 0 || py >= H) continue;
        const uint32_t *srow = g_logo + (size_t)y * g_logo_w;
        for (int x = 0; x < g_logo_w; x++) {
            int px = ox + x; if (px < 0 || px >= W) continue;
            uint32_t s = srow[x];
            unsigned a = (s >> 24) * amul / 255;
            if (!a) continue;
            uint32_t *d = bb + (size_t)py * W + px;
            unsigned dr = (*d >> 16) & 255, dg = (*d >> 8) & 255, db = *d & 255;
            unsigned nr = rm ? (((s >> 16) & 255) * a + dr * (255 - a)) / 255 : dr;
            unsigned ng = gm ? (((s >> 8) & 255) * a + dg * (255 - a)) / 255 : dg;
            unsigned nb = bm ? ((s & 255) * a + db * (255 - a)) / 255 : db;
            *d = 0xff000000u | (nr << 16) | (ng << 8) | nb;
        }
    }
}

/* advance the streamed animation: load the next frame from the cached file when its delay elapses.
   Only ONE frame lives in RAM (g_logo); frames are read from the SD file on demand. */
static void anim_tick(void) {
    if (!g_anim_f || !g_logo) return;
    if (g_reduce_motion) {                             /* paused: hold frame 0 */
        if (g_anim_cur != 0) { fseek(g_anim_f, g_anim_off[0], SEEK_SET);
            if (fread(g_logo, 4, (size_t)g_logo_w * g_logo_h, g_anim_f) == (size_t)g_logo_w * g_logo_h) g_anim_cur = 0; }
        return;
    }
    if (g_anim_cur >= 0 && (g_time - g_anim_t0) * 1000.0 < g_anim_delay[g_anim_cur]) { a_busy = 1; return; }
    int next = g_anim_cur + 1;
    if (next >= g_anim_n) {
        if (g_anim_loop != 0 && g_anim_loops + 1 >= g_anim_loop) next = g_anim_n - 1;   /* stop on last frame */
        else { next = 0; g_anim_loops++; }
    }
    if (next != g_anim_cur) {
        fseek(g_anim_f, g_anim_off[next], SEEK_SET);
        if (fread(g_logo, 4, (size_t)g_logo_w * g_logo_h, g_anim_f) == (size_t)g_logo_w * g_logo_h) g_anim_cur = next;
    }
    g_anim_t0 = g_time;
    a_busy = 1;
}

/* logo overlay with an effect that targets the logo only: 1=pulse (alpha breath), 2=glitch (RGB split) */
static void draw_logo(void) {
    anim_tick();
    if (!g_logo || !g_logo_on) return;
    int cx = g_logo_x < 0 ? (W - g_logo_w) / 2 : g_logo_x;
    int cy = g_logo_y < 0 ? (H - g_logo_h) / 2 : g_logo_y;
    unsigned amul = 255; int dx = 0;
    if (!g_reduce_motion) {
        if (g_logo_fx == 1) {                                  /* slow breath, 2 s */
            float ph = (float)(g_time - (long)(g_time / 2.0) * 2.0) / 2.0f;
            amul = 170 + (unsigned)(85 * (0.5f + 0.5f * sinf(ph * 6.2831853f)));
            a_busy = 1;
        } else if (g_logo_fx == 2) {                           /* chromatic-aberration glitch */
            float ph = (float)(g_time - (long)g_time);
            dx = (int)(3 * (0.5f + 0.5f * sinf(ph * 6.2831853f * 4)));
            a_busy = 1;
        }
    }
    if (dx > 0) {
        blit_logo(cx - dx, cy, amul, 1, 0, 0);                 /* red shifted left */
        blit_logo(cx + dx, cy, amul, 0, 0, 1);                 /* blue shifted right */
        blit_logo(cx, cy, amul, 0, 1, 0);                      /* green centered */
        blit_logo(cx, cy, amul / 2, 1, 1, 1);                  /* faint full keeps the shape legible */
    } else {
        blit_logo(cx, cy, amul, 1, 1, 1);
    }
}

/* layout dispatch: each theme picks its composition, then effect + logo layers are overlaid */
static void draw_dashboard(int live) {
    if (th->layout == LAYOUT_PLANK) draw_plank(live);
    else draw_cards(live);
    draw_fx();
    draw_logo();
}

/* declarative scene engine: when scene.txt is present it replaces the built-in dashboards */
#include "scene.inc"

/* ---------- system screens: waiting for the PC, and the PC shutting down ----------
   Always drawn in the PLAN K palette, whatever theme or scene is in use, so they read as Brick Studio. */
#define WAIT_AFTER 10.0          /* seconds without a frame before the waiting screen replaces the dashboard */
#define BOOM_LEN 0.85            /* seconds of flash after the countdown reaches zero */

/* an outlined rounded box, t px thick, drawn on a ground of colour bg */
static void sy_frame(int x, int y, int w, int h, int r, int t, uint32_t c, uint32_t bg) {
    unsigned pa = g_panel_a; g_panel_a = 255;
    rrect(x, y, w, h, r, c);
    rrect(x + t, y + t, w - 2 * t, h - 2 * t, r > t ? r - t : 0, bg);
    g_panel_a = pa;
}

/* Text enlarged k times (bilinear over the glyph's coverage), placed by its ink: the box of what is actually
   drawn is centred on (xc, yc). A slanted face carries its ink to the right of its advance, so centring on
   the advance would sit off the axis. */
static void sy_big(int fi, int xc, int yc, uint32_t c, const char *s, float k) {
    Font *ft = &fonts[fi];
    int l = 1 << 20, r = -(1 << 20), t = 1 << 20, b = -(1 << 20), pen = 0;      /* ink box in glyph pixels, pen at 0, baseline at 0 */
    for (const char *q = s; *q; q++) {
        int g = (unsigned char)*q - 32;
        if (g < 0 || g >= ft->count) g = '?' - 32;
        int bw = ft->bw[g];
        const uint8_t *src = ft->px[g];
        for (int j = 0; j < ft->height; j++)
            for (int i = 0; i < bw; i++)
                if (src[j * bw + i] >= 48) {
                    int x = pen - FPAD + i, y = j - ft->ascent;
                    if (x < l) l = x;
                    if (x > r) r = x;
                    if (y < t) t = y;
                    if (y > b) b = y;
                }
        pen += ft->adv[g];
    }
    if (r < l) return;
    float ox = xc - k * (l + r + 1) / 2.0f, oy = yc - k * (t + b + 1) / 2.0f;    /* where the pen origin and the baseline land */
#ifdef PCMON_QA
    if (qa_on) qa_log(0, (int)(ox + k * l), (int)(oy + k * t), (int)(ox + k * (r + 1)), (int)(oy + k * (b + 1)), s);
#endif
    float x = ox;
    int y0 = (int)(oy - ft->ascent * k), dh = (int)(ft->height * k);
    for (; *s; s++) {
        int g = (unsigned char)*s - 32;
        if (g < 0 || g >= ft->count) g = '?' - 32;
        int bw = ft->bw[g], dw = (int)(bw * k), gx = (int)(x - FPAD * k);
        const uint8_t *src = ft->px[g];
        for (int j = 0; j < dh; j++) {
            int py = y0 + j;
            if (py < 0 || py >= H) continue;
            float sy = (j + 0.5f) / k - 0.5f;
            int j0 = (int)sy; if (sy < 0) j0 = 0;
            int j1 = j0 + 1 < ft->height ? j0 + 1 : j0;
            float fy = sy - j0; if (fy < 0) fy = 0;
            for (int i = 0; i < dw; i++) {
                int px = gx + i;
                if (px < 0 || px >= W) continue;
                float sx = (i + 0.5f) / k - 0.5f;
                int i0 = (int)sx; if (sx < 0) i0 = 0;
                int i1 = i0 + 1 < bw ? i0 + 1 : i0;
                float fx = sx - i0; if (fx < 0) fx = 0;
                float a = (src[j0 * bw + i0] * (1 - fx) + src[j0 * bw + i1] * fx) * (1 - fy) + (src[j1 * bw + i0] * (1 - fx) + src[j1 * bw + i1] * fx) * fy;
                if (a < 1) continue;
                uint32_t *p = bb + (size_t)py * W + px;
                *p = mix(*p, c, (unsigned)a);
            }
        }
        x += ft->adv[g] * k;
    }
}

/* the frame both screens share: ground, name, one status word, the header rule */
static void sy_header(const char *status, uint32_t dot) {
    rect(0, 0, W, H, C_BG, 255);
    int x = text(F_T, 40, 44, C_TEXT, "BRICK STUDIO") + 18;
    disc(x + 7, 34, 7, dot);
    text(F_S, x + 22, 42, dot, status);
    rect(40, 60, W - 80, 2, C_RULE, 255);
}

/* a status line as on the dashboards: dim capital label, bold value. state: 1 good, 0 bad, -1 still open (a ring) */
static void sy_row(int y, int state, const char *label, const char *value) {
    disc(272, y - 9, 7, state > 0 ? C_ACCENT : (state == 0 ? C_HOT : C_DIM));
    if (state < 0) disc(272, y - 9, 4, C_BG);
    text(F_S, 298, y, C_DIM, label);
    text_r(F_M, 752, y, C_TEXT, value);
}

/* No data from the PC: a PC and a Brick with a light running along the cable between them. */
static void draw_waiting(void) {
    const Theme *keep = th; th = &themes[0];
    int usb = g_usb != 0;                                /* not known counts as connected */
    sy_header(usb ? "WAITING" : "NO USB", usb ? C_DIM : C_HOT);

    /* the group is 430 px wide and centred on the screen's axis: monitor 297..453, cable, Brick 635..727 */
    int cy = 252;
    sy_frame(297, cy - 58, 156, 104, 12, 5, C_TEXT, C_BG);          /* the PC: a monitor on its stand */
    rect(363, cy + 46, 24, 16, C_TEXT, 255);
    rect(333, cy + 62, 84, 5, C_TEXT, 255);
    rect(317, cy - 38, 60, 5, C_ACCENT, 255);                        /* three bars: the Brick Studio mark */
    rect(317, cy - 24, 92, 5, C_TRACK, 255);
    rect(317, cy - 10, 76, 5, C_TRACK, 255);
    sy_frame(635, cy - 66, 92, 132, 14, 5, C_TEXT, C_BG);           /* the Brick: screen above, d-pad and buttons below */
    rect(649, cy - 52, 64, 50, C_TRACK, 255);
    rect(652, cy + 24, 20, 6, C_TRACK, 255); rect(659, cy + 17, 6, 20, C_TRACK, 255);
    disc(705, cy + 20, 5, C_TRACK); disc(694, cy + 34, 5, C_TRACK);
    int lit = usb ? (int)(g_time / 0.25) % 8 : -1;                   /* 6 dots, then a short pause */
    for (int i = 0; i < 6; i++) {
        if (!usb && (i == 2 || i == 3)) continue;                    /* the cable is out: the line is broken... */
        int on = i == lit;
        disc(484 + i * 24, cy, on ? 7 : 5, on ? C_ACCENT : C_TRACK);
    }
    if (!usb) for (int d = -10; d <= 10; d++) { rect(544 + d - 2, cy + d - 2, 4, 4, C_HOT, 255); rect(544 + d - 2, cy - d - 2, 4, 4, C_HOT, 255); }   /* ...with a cross in the gap */

    text_c(F_L, W / 2, 440, C_TEXT, "WAITING FOR PC");
    text_c(F_S, W / 2, 488, C_DIM, usb ? "Open Brick Studio on the PC" : "Plug the Brick into the PC with a USB cable");
    sy_row(580, usb ? 1 : 0, "USB CABLE", usb ? "connected" : "not connected");
    sy_row(624, -1, "BRICK STUDIO", have_data ? "stopped sending" : "no data yet");
    text(F_S, 40, 761, C_DIM, "B exit");
    th = keep;
}

/* The PC is shutting down: big seconds, a fuse burning down, a flash, then the display closes.
   Returns 1 when it is over. */
static int draw_shutdown(void) {
    double left = g_bye_len - (mono_now() - g_bye_at);
    if (left < -BOOM_LEN) { rect(0, 0, W, H, 0x000000, 255); return 1; }
    const Theme *keep = th; th = &themes[0];
    if (left > 0) {
        int n = (int)left + 1;                               /* 5, 4, 3, 2, 1 */
        float fr = (float)(n - left);                        /* 0..1 through this second */
        sy_header("PC SHUTTING DOWN", C_HOT);
        if (fr < 0.15f) rect(0, 62, W, H - 62, C_HOT, (unsigned)(46 * (1 - fr / 0.15f)));      /* each second lands with a flash */
        float pop = fr < 0.2f ? 1 - fr / 0.2f : 0;           /* ...and the digit settles from slightly larger */
        sy_big(F_XL, W / 2, 300, n <= 3 ? C_HOT : C_TEXT, fmt("%d", n), 2.0f + 0.3f * pop * pop);
        bar(212, 440, 600, 30, (float)(left / g_bye_len * 100), C_HOT);
        text_c(F_T, W / 2, 540, C_TEXT, "GOODBYE");
        text_c(F_S, W / 2, 582, C_DIM, "This display closes when the countdown ends");
        text(F_S, 40, 761, C_DIM, "B close now");
    } else {
        float t = (float)(-left);
        if (t < 0.10f) rect(0, 0, W, H, C_TEXT, 255);                                   /* white-hot */
        else {
            float p = t < 0.55f ? (t - 0.10f) / 0.45f : 1;                              /* the word grows on the hot ground... */
            rect(0, 0, W, H, C_HOT, 255);
            sy_big(F_L, W / 2, H / 2, 0x000000, "BOOM", 2.0f + p);
            if (t >= 0.55f) rect(0, 0, W, H, 0x000000, (unsigned)((t - 0.55f) / (BOOM_LEN - 0.55f) * 255));   /* ...then all of it goes dark together */
        }
    }
    th = keep;
    return 0;
}
/* "--bench-tr": every screen change run on two made-up pictures in memory. Prints how long a frame takes on this
   machine, and a checksum of what was drawn at four moments (a quarter, half and three quarters of the way going
   forward, half-way going back), so that the build for the Brick and the build for the PC can be shown to draw
   the same picture. It does not open the screen, the socket or any file, so it can run beside the display. */
static int bench_transitions(void) {
    static const char *name[TR_N] = { "slide", "depth", "fade", "zoom", "sweep", "blinds", "glitch" };
    static const double at[4] = { 0.25, 0.5, 0.75, 0.5 };
    const size_t all = sizeof(uint32_t) * W * H;
    uint32_t *pic = malloc(all);
    bb = malloc(all); sc_prev = malloc(all); sc_tmp = malloc(all);
    if (!pic || !bb || !sc_prev || !sc_tmp) return 1;
    for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) {
        sc_prev[(size_t)y * W + x] = 0xff000000u | ((unsigned)(x * 255 / W) << 16) | ((unsigned)(y * 255 / H) << 8) | ((x ^ y) & 255);
        pic[(size_t)y * W + x] = 0xff000000u | ((unsigned)(y * 255 / H) << 16) | (((x * 7) ^ (y * 3)) & 255) << 8 | (unsigned)(x * 255 / W);
    }
    const int frames = 24;
    for (int k = 0; k < TR_N; k++) {
        double sum = 0, worst = 0;
        for (int i = 0; i < frames; i++) {
            memcpy(bb, pic, all);
            struct timespec t0, t1;
            clock_gettime(CLOCK_MONOTONIC, &t0);
            sc_transition(k, (i + 0.5) / frames, i & 1 ? -1 : 1, 0xC3D2A5);
            clock_gettime(CLOCK_MONOTONIC, &t1);
            double ms = (t1.tv_sec - t0.tv_sec) * 1e3 + (t1.tv_nsec - t0.tv_nsec) / 1e6;
            sum += ms; if (ms > worst) worst = ms;
        }
        printf("%-7s avg %5.1f ms  worst %5.1f ms  drawn", name[k], sum / frames, worst);
        for (int j = 0; j < 4; j++) {
            memcpy(bb, pic, all);
            sc_transition(k, at[j], j == 3 ? -1 : 1, 0xC3D2A5);
            uint32_t h = 2166136261u;                                  /* FNV-1a over the colour of every pixel */
            for (size_t i = 0; i < (size_t)W * H; i++) { h ^= bb[i] & 0xffffffu; h *= 16777619u; }
            printf(" %08x", (unsigned)h);
        }
        printf("\n");
    }
    return 0;
}
#ifndef PCMON_QA   /* device-only: persistence, signals, input, socket, main loop */

/* ---------- wallpaper (preprocessed on the PC, no decoder on the device) ----------
   Format PBI1: "PBI1", u16 w, u16 h, then w*h little-endian RGB565. The PC importer
   (pc/import-asset.ps1) fits any image to 1024x768 and writes this; the device just unpacks it. */
static void load_wallpaper(const char *path) {
    FILE *f = fopen(path, "rb");
    if (!f) return;
    char magic[4]; uint16_t w = 0, h = 0;
    if (fread(magic, 1, 4, f) != 4 || memcmp(magic, "PBI1", 4) ||
        fread(&w, 2, 1, f) != 1 || fread(&h, 2, 1, f) != 1 || w != W || h != H) { fclose(f); return; }
    uint16_t *row = malloc(sizeof(uint16_t) * W);
    uint32_t *img = malloc(sizeof(uint32_t) * W * H);
    if (row && img) {
        for (int y = 0; y < H; y++) {
            if (fread(row, 2, W, f) != (size_t)W) { free(img); img = NULL; break; }
            for (int x = 0; x < W; x++) {
                uint16_t p = row[x];
                uint32_t r = (p >> 11) & 0x1f, g = (p >> 5) & 0x3f, b = p & 0x1f;
                r = (r * 255 + 15) / 31; g = (g * 255 + 31) / 63; b = (b * 255 + 15) / 31;
                img[y * W + x] = (r << 16) | (g << 8) | b;
            }
        }
    }
    free(row);
    fclose(f);
    if (img) { free(g_wall); g_wall = img; }
}

/* PBA1: "PBA1", u16 w, u16 h, then w*h little-endian 0xAARRGGBB (alpha preserved). For logos/overlays. */
static void load_logo(const char *path) {
    FILE *f = fopen(path, "rb");
    if (!f) return;
    char magic[4]; uint16_t w = 0, h = 0;
    if (fread(magic, 1, 4, f) != 4 || memcmp(magic, "PBA1", 4) ||
        fread(&w, 2, 1, f) != 1 || fread(&h, 2, 1, f) != 1 || w < 1 || h < 1 || w > W || h > H) { fclose(f); return; }
    uint32_t *img = malloc(sizeof(uint32_t) * w * h);
    if (img && fread(img, 4, (size_t)w * h, f) == (size_t)w * h) { free(g_logo); g_logo = img; g_logo_w = w; g_logo_h = h; }
    else free(img);
    fclose(f);
}

/* PBAN: "PBAN", u16 w,h,nframes,loop(0=inf), then per frame: u16 delay_ms, w*h 0xAARRGGBB.
   Keeps the file open and streams one frame at a time; only a single-frame buffer lives in RAM. */
static void load_anim(const char *path) {
    FILE *f = fopen(path, "rb");
    if (!f) return;
    char magic[4]; uint16_t w = 0, h = 0, n = 0, loop = 0;
    if (fread(magic, 1, 4, f) != 4 || memcmp(magic, "PBAN", 4) ||
        fread(&w, 2, 1, f) != 1 || fread(&h, 2, 1, f) != 1 || fread(&n, 2, 1, f) != 1 || fread(&loop, 2, 1, f) != 1 ||
        w < 1 || h < 1 || w > W || h > H || n < 1 || n > 256) { fclose(f); return; }
    uint32_t *buf = malloc(sizeof(uint32_t) * w * h);
    if (!buf) { fclose(f); return; }
    long fsz = (long)w * h * 4;
    int got = 0;
    for (int i = 0; i < n; i++) {
        uint16_t d = 0;
        if (fread(&d, 2, 1, f) != 1) break;
        g_anim_delay[i] = d < 20 ? 20 : d;
        g_anim_off[i] = ftell(f);
        if (fseek(f, fsz, SEEK_CUR) != 0) break;
        got++;
    }
    if (got < 1) { free(buf); fclose(f); return; }
    free(g_logo); g_logo = buf; g_logo_w = w; g_logo_h = h;
    if (g_anim_f) fclose(g_anim_f);
    g_anim_f = f; g_anim_n = got; g_anim_loop = loop; g_anim_loops = 0; g_anim_cur = -1; g_anim_t0 = 0;
}

/* ---------- remembered theme / page (one tiny file next to the app) ---------- */
#define STATE_FILE "pcmon.cfg"
static void state_load(void) {
    FILE *f = fopen(STATE_FILE, "r");
    int t = 0, p = 0;
    if (!f) return;
    if (fscanf(f, "%d %d", &t, &p) == 2) {
        if (t >= 0 && t < NTHEME && !(g_scene && g_scene->th >= 0)) cur_theme = t;   /* a Studio theme keeps the colours it was saved with */
        if (p >= 0 && p < NPAGE) cur_page = p;
    }
    fclose(f);
    th = &themes[cur_theme];
}
static void state_save(void) {
    FILE *f = fopen(STATE_FILE, "w");
    if (!f) return;
    fprintf(f, "%d %d\n", cur_theme, cur_page);
    fclose(f);
}

/* ---------- main loop ---------- */
static volatile sig_atomic_t quit;
static void on_sig(int s) { (void)s; quit = 1; }

static double since(const struct timespec *t) {
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (now.tv_sec - t->tv_sec) + (now.tv_nsec - t->tv_nsec) / 1e9;
}

int main(int argc, char **argv) {
    if (argc > 1 && !strcmp(argv[1], "--bench-tr")) return bench_transitions();
    const char *fontpath = argc > 1 ? argv[1] : "fonts.bin";
    signal(SIGTERM, on_sig); signal(SIGINT, on_sig); signal(SIGHUP, on_sig);
    signal(SIGPIPE, SIG_IGN);

    if (fonts_load(fontpath)) return 1;

    /* loopback only: not reachable from Wi-Fi, only through adb forward over USB */
    int lfd = socket(AF_INET, SOCK_STREAM, 0);
    int one = 1;
    setsockopt(lfd, SOL_SOCKET, SO_REUSEADDR, &one, sizeof one);
    struct sockaddr_in sa = { .sin_family = AF_INET, .sin_port = htons(PORT) };
    sa.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
    if (lfd < 0 || bind(lfd, (struct sockaddr *)&sa, sizeof sa) || listen(lfd, 1)) {
        perror("listen 127.0.0.1"); return 1;   /* most likely already running */
    }
    fcntl(lfd, F_SETFL, O_NONBLOCK);

    if (fb_init()) return 1;
    load_wallpaper("wallpaper.pbimg");   /* optional background layer next to the app */
    load_anim("logo.pban");              /* animated logo (PBAN) takes precedence... */
    if (!g_logo) load_logo("logo.pba");  /* ...otherwise a static logo */
    sc_poll();                           /* scene.txt (from Brick Studio) replaces the built-in dashboards */
    struct timespec last_scpoll = {0};

    int infd[8], nin = 0;
    for (int i = 0; i < 8; i++) {
        char p[32];
        snprintf(p, sizeof p, "/dev/input/event%d", i);
        int fd = open(p, O_RDONLY | O_NONBLOCK);
        if (fd >= 0) infd[nin++] = fd;
    }

    int cfd = -1;
    static char buf[LINEBUF];
    size_t blen = 0;
    struct timespec last_rx = {0}, last_draw = {0};
    int dirty = 1, state_dirty = 0, shown_page = -1;
    state_load();

    while (!quit) {
        struct pollfd pf[10];
        int np = 0;
        pf[np++] = (struct pollfd){ lfd, POLLIN, 0 };
        int ci = -1;
        if (cfd >= 0) { ci = np; pf[np++] = (struct pollfd){ cfd, POLLIN, 0 }; }
        int ii = np;
        for (int i = 0; i < nin; i++) pf[np++] = (struct pollfd){ infd[i], POLLIN, 0 };
        /* frame pacing: ~30 fps while values are moving, ~12 fps for the slow graph scroll and
           pulses, and an idle tick when there is nothing to animate */
        int scene_anim = g_scene && g_scene->has_anim && !g_reduce_motion;
        int animating = (have_data && since(&last_frame) < 4) || scene_anim;
        /* a scene paces itself: 30 fps only while a number is rolling, otherwise exactly when the
           animated backdrop's next frame is due */
        int tw = !animating ? 500 : (a_busy ? 16 : 70);
        if (g_scene && g_scene->dash) { if (sc_wait_ms < tw) tw = sc_wait_ms; }   /* theme cadence over a scene backdrop */
        else if (g_scene) tw = a_busy ? 33 : sc_wait_ms;
        if (g_scene && (sc_tr_pending || sc_tr_t0 >= 0 || g_go_want >= 0)) tw = 6;       /* screens changing: as many frames as the Brick can make */
        int waiting = !have_data || since(&last_frame) > WAIT_AFTER;
        if (g_bye_len > 0) tw = 16;                      /* the countdown animates at full rate */
        else if (waiting && tw > 125) tw = 125;          /* the light on the waiting screen */
        poll(pf, np, tw);
        if (since(&last_scpoll) >= 1.0) {
            sc_poll(); led_tick(); clock_gettime(CLOCK_MONOTONIC, &last_scpoll); dirty = 1;
            FILE *uf = fopen("/sys/class/power_supply/axp2202-usb/online", "r");
            if (uf) { int c = fgetc(uf); g_usb = c == '1' ? 1 : (c == '0' ? 0 : -1); fclose(uf); }
        }

        if (pf[0].revents & POLLIN) {
            int n = accept(lfd, NULL, NULL);
            if (n >= 0) {
                if (cfd >= 0) close(cfd);          /* newest connection wins */
                cfd = n; blen = 0;
                fcntl(cfd, F_SETFL, O_NONBLOCK);
                clock_gettime(CLOCK_MONOTONIC, &last_rx);
                ci = -1;
            }
        }
        if (ci >= 0 && (pf[ci].revents & (POLLIN | POLLHUP | POLLERR))) {
            ssize_t r = read(cfd, buf + blen, sizeof buf - 1 - blen);
            if (r > 0) {
                blen += (size_t)r;
                clock_gettime(CLOCK_MONOTONIC, &last_rx);
                char *nl;
                while ((nl = memchr(buf, '\n', blen))) {
                    *nl = 0;
                    parse_line(buf);
                    dirty = 1;
                    size_t used = (size_t)(nl - buf) + 1;
                    memmove(buf, nl + 1, blen - used);
                    blen -= used;
                }
                if (blen >= sizeof buf - 1) { close(cfd); cfd = -1; blen = 0; }   /* oversized line: drop */
            } else if (r == 0 || (errno != EAGAIN && errno != EINTR)) {
                close(cfd); cfd = -1; blen = 0;
            }
        }
        if (cfd >= 0 && since(&last_rx) > 10) { close(cfd); cfd = -1; blen = 0; }

        for (int i = 0; i < nin; i++) {
            if (!(pf[ii + i].revents & POLLIN)) continue;
            struct input_event ev[16];
            ssize_t r = read(infd[i], ev, sizeof ev);
            for (int k = 0; r > 0 && k < (int)(r / sizeof ev[0]); k++) {
                int dpage = 0, dtheme = 0;
                if (ev[k].type == EV_KEY && ev[k].value == 1) {
                    switch (ev[k].code) {
                    case BTN_SOUTH: case BTN_MODE: quit = 1; break;            /* B, MENU */
                    case BTN_EAST: dtheme = 1; break;                           /* A: next color theme */
                    case BTN_NORTH: case BTN_WEST: dtheme = -1; break;          /* X / Y: previous theme */
                    case BTN_TL: case KEY_LEFT: case BTN_DPAD_LEFT: dpage = -1; break;
                    case BTN_TR: case KEY_RIGHT: case BTN_DPAD_RIGHT: dpage = 1; break;
                    }
                } else if (ev[k].type == EV_ABS && ev[k].code == ABS_HAT0X && ev[k].value != 0) {
                    dpage = ev[k].value;                                        /* d-pad left / right */
                }
                if (dpage && g_scene && g_scene->nscr > 1) { sc_goto(sc_cur + (dpage > 0 ? 1 : -1)); sc_last_input = g_time; }   /* L/R: next / previous screen, rotation pauses */
                else if (dpage) cur_page = (cur_page + (dpage > 0 ? 1 : NPAGE - 1)) % NPAGE;
                if (dtheme) { cur_theme = (cur_theme + (dtheme > 0 ? 1 : NTHEME - 1)) % NTHEME; th = &themes[cur_theme]; }
                if (dpage || dtheme) { dirty = 1; state_dirty = 1; }
            }
        }
        if (state_dirty && !dirty) { state_save(); state_dirty = 0; }

        int live = have_data && since(&last_frame) < 4;
        if (dirty || live || scene_anim || g_bye_len > 0 || (waiting && since(&last_draw) >= 0.12) || since(&last_draw) >= 1.0) {
            struct timespec tn;
            clock_gettime(CLOCK_MONOTONIC, &tn);
            g_time = tn.tv_sec + tn.tv_nsec / 1e9;
            double dt = since(&last_draw);
            if (dt > 0.2) dt = 0.2;
            g_dt = (float)dt;
            a_k = (float)(dt / (dt + 0.12));             /* ease-out, about 0.4 s to settle */
            a_busy = 0;
            if (a_snap > 0) a_snap--;
            double sc = since(&last_frame) / sample_dt;
            g_scroll = sc > 1 ? 1 : (float)sc;
            if (cur_page != shown_page) { anim_reset(); shown_page = cur_page; }   /* count up on a page change */
            g_live = live;
            if (g_bye_len > 0) { if (draw_shutdown()) quit = 1; }
            else if (waiting) draw_waiting();
            else if (g_scene) draw_scene();
            else draw_dashboard(live);
            fb_present();
            clock_gettime(CLOCK_MONOTONIC, &last_draw);
            dirty = 0;
        }
    }

    led_restore();                                   /* the Brick's own LED look comes back */
    if (cfd >= 0) close(cfd);
    close(lfd);
    fb_close();
    return 0;
}
#endif /* !PCMON_QA */

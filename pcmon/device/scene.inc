/*
 * scene.inc - declarative scene engine (included by pcmon.c).
 *
 * A scene is an ordered list of layers: wallpaper, animated background, images/logos (alpha) and
 * freeform telemetry widgets bound to sensor ids. It is described by a small text document
 * (scene.txt, compiled by Brick Studio from the scene JSON) - data only, nothing is executed.
 * The same code renders the Windows preview (host build) and the Brick, so they cannot diverge.
 *
 *   pcscene1 bg=RRGGBB
 *   L t=wall f=file.pbimg scrim=0..255
 *   L t=anim f=file.pbv|file.pban x= y= op=
 *   L t=img  f=file.pba x= y= op=
 *   (header also: vig=0|1 edge vignette, scan=0|1 scanlines)
 *   L t=wid  k=value|bar|spark|text|clock|gauge s=<sensor> x= y= w= h= sf=none|glass|frost|solid|outline
 *            fg= ac= bgc= bga= rad= fs=0..3 dec= al=0|1|2 lbl= unit= txt=      ('_' = space)
 *            bw= bc= (border px, colour)  sh=0..3 (drop shadow)  bl=0..3 (real backdrop blur)  mn= mx= (range)
 */
#define SC_MAXL 96
#define SC_MAXS 8                /* screens in one theme */
#define SC_MAXF 400
enum { LT_WALL, LT_IMG, LT_ANIM, LT_WID };
enum { WK_VALUE, WK_BAR, WK_SPARK, WK_TEXT, WK_CLOCK, WK_GAUGE, WK_SEC };   /* WK_SEC: a PLAN K section (pcmon.c sec_*) placed as a layer */
enum { SF_NONE, SF_GLASS, SF_FROST, SF_SOLID, SF_OUTLINE };

typedef struct {
    FILE *f;
    int w, h, n, loop, loops, cur, scale, opaque;   /* opaque: RGB565 frames (PBV1), else 0xAARRGGBB (PBAN) */
    long off[SC_MAXF];
    uint16_t delay[SC_MAXF];
    double t0;
    uint32_t *buf;                                  /* the single decoded frame kept in RAM */
    uint16_t *row;
} ScAnim;

typedef struct {
    int type, x, y, w, h, op, scrim;
    uint32_t *px; int pw, ph;
    ScAnim *an;
    int kind, surf, fs, dec, align, rad, bga;
    uint32_t fg, ac, bgc;
    char sid[16], label[40], unit[12], txt[64];
    float cur;
    int gl;                         /* image: glow 0..3 in the picture's own colour */
    int bw, sh, bl, noease;         /* border width px, drop shadow 0..3, backdrop blur 0..3, jump instead of roll */
    uint32_t bc;                    /* border colour */
    float mn, mx;                   /* value range for bar / gauge */
    int tsh;                        /* text shadow 0..3 px */
    char file[48]; int shared;      /* asset file; shared = the pixels belong to an earlier layer (same file on another screen) */
    int fx, fp, fd;                 /* image effect none|glitch|pulse|blink|float, every fp ms, lasting fd ms */
} ScLayer;

typedef struct {
    int n, has_anim, vig, scan, dash, dasha, th, nlb, ts;   /* ts: text shadow under the dashboard, 0..3 px */
    int nscr, rot, resume, tbg, has_accent;                 /* screens; auto-rotate every rot s (0 = off), resume s after a key press;
                                                               tbg: background follows the theme; accent override */
    int tr, trd;                                            /* how screens change (TR_*), and for how many milliseconds */
    uint32_t accent;
    struct { char name[24]; int first, n, dur; } scr[SC_MAXS];   /* th: theme the dashboard starts in (-1 = keep) */
    char lbk[LB_MAX][12], lbv[LB_MAX][16];              /* renamed dashboard titles */
    uint32_t bg; ScLayer L[SC_MAXL];
} Scene;

static Scene *g_scene;
static int sc_wait_ms = 500;     /* how long the main loop may sleep before the scene needs another frame */
static int sc_manual;                        /* preview host: the editor picks the screen, no auto-rotation */
/* How one screen gives way to the next (header: tr=N, trd=milliseconds). TR_MIX takes another one each time. */
enum { TR_SLIDE, TR_DEPTH, TR_FADE, TR_ZOOM, TR_SWEEP, TR_BLINDS, TR_GLITCH, TR_N, TR_MIX = 9 };
static int sc_cur, sc_tr_pending, sc_tr_dir; /* screen shown; a change from the previous screen is due; +1 = the new screen comes in from the right */
static int sc_tr_kind, sc_tr_mix, sc_tr_arm; /* the effect of the change in progress; how many changes Mix has made; its clock starts with the next frame */
static unsigned sc_tr_seed;                  /* counts the changes: the fault of the Glitch effect falls differently each time */
static double sc_last_input = -1e9, sc_last_rot, sc_tr_t0 = -1;
static uint32_t *sc_prev, *sc_tmp, *sc_next; /* last frame of the screen we are leaving; scratch; the incoming screen as first drawn */

static void sc_goto(int idx) {
    Scene *s = g_scene;
    if (!s || s->nscr < 2) return;
    int dir = idx < sc_cur ? -1 : 1;         /* asked for before wrapping: "next" from the last screen still moves forward */
    idx = ((idx % s->nscr) + s->nscr) % s->nscr;
    if (idx == sc_cur) return;
    if (!g_reduce_motion) {
        if (!sc_prev) sc_prev = malloc(sizeof(uint32_t) * W * H);
        if (!sc_tmp) sc_tmp = malloc(sizeof(uint32_t) * W * H);
        if (!sc_next) sc_next = malloc(sizeof(uint32_t) * W * H);
        if (sc_prev && sc_tmp && sc_next) {
            static const int mix[] = { TR_DEPTH, TR_SWEEP, TR_ZOOM, TR_BLINDS, TR_GLITCH, TR_SLIDE };
            memcpy(sc_prev, bb, sizeof(uint32_t) * W * H); sc_tr_pending = 1; sc_tr_dir = dir; sc_tr_seed++;
            sc_tr_kind = s->tr == TR_MIX ? mix[sc_tr_mix++ % (int)(sizeof mix / sizeof mix[0])] : s->tr;
        }
    }
    sc_cur = idx; sc_last_rot = g_time;
    a_snap = 2;                              /* a screen that comes into view shows the real readings at once, never a half-way number */
}

/* ---------- assets ---------- */
static uint32_t *sc_load_pbi(const char *path, int *pw, int *ph) {
    FILE *f = fopen(path, "rb");
    if (!f) return NULL;
    char m[4]; uint16_t w = 0, h = 0;
    if (fread(m, 1, 4, f) != 4 || memcmp(m, "PBI1", 4) || fread(&w, 2, 1, f) != 1 || fread(&h, 2, 1, f) != 1 ||
        w < 1 || h < 1 || w > W || h > H) { fclose(f); return NULL; }
    uint16_t *row = malloc(sizeof(uint16_t) * w);
    uint32_t *img = malloc(sizeof(uint32_t) * w * h);
    int ok = row && img;
    for (int y = 0; ok && y < h; y++) {
        if (fread(row, 2, w, f) != (size_t)w) { ok = 0; break; }
        for (int x = 0; x < w; x++) {
            uint16_t p = row[x];
            uint32_t r = (p >> 11) & 31, g = (p >> 5) & 63, b = p & 31;
            img[y * w + x] = 0xff000000u | (((r * 255 + 15) / 31) << 16) | (((g * 255 + 31) / 63) << 8) | ((b * 255 + 15) / 31);
        }
    }
    free(row); fclose(f);
    if (!ok) { free(img); return NULL; }
    *pw = w; *ph = h;
    return img;
}

static uint32_t *sc_load_pba(const char *path, int *pw, int *ph) {
    FILE *f = fopen(path, "rb");
    if (!f) return NULL;
    char m[4]; uint16_t w = 0, h = 0;
    if (fread(m, 1, 4, f) != 4 || memcmp(m, "PBA1", 4) || fread(&w, 2, 1, f) != 1 || fread(&h, 2, 1, f) != 1 ||
        w < 1 || h < 1 || w > W || h > H) { fclose(f); return NULL; }
    uint32_t *img = malloc(sizeof(uint32_t) * w * h);
    if (!img || fread(img, 4, (size_t)w * h, f) != (size_t)w * h) { free(img); fclose(f); return NULL; }
    fclose(f);
    *pw = w; *ph = h;
    return img;
}

/* PBAN: u16 w,h,n,loop ; frames: u16 delay + w*h 0xAARRGGBB
   PBV1: u16 w,h,n,loop,scale ; frames: u16 delay + w*h RGB565 (opaque, drawn scale x) */
static ScAnim *sc_open_anim(const char *path) {
    FILE *f = fopen(path, "rb");
    if (!f) return NULL;
    char m[4]; uint16_t w = 0, h = 0, n = 0, loop = 0, scale = 1;
    if (fread(m, 1, 4, f) != 4) { fclose(f); return NULL; }
    int opaque = !memcmp(m, "PBV1", 4);
    if ((!opaque && memcmp(m, "PBAN", 4)) || fread(&w, 2, 1, f) != 1 || fread(&h, 2, 1, f) != 1 ||
        fread(&n, 2, 1, f) != 1 || fread(&loop, 2, 1, f) != 1 || (opaque && fread(&scale, 2, 1, f) != 1) ||
        w < 1 || h < 1 || w > W || h > H || n < 1 || scale < 1 || scale > 4) { fclose(f); return NULL; }
    ScAnim *a = calloc(1, sizeof *a);
    if (!a) { fclose(f); return NULL; }
    a->buf = malloc(sizeof(uint32_t) * w * h);
    a->row = opaque ? malloc(sizeof(uint16_t) * w) : NULL;
    long fsz = (long)w * h * (opaque ? 2 : 4);
    int got = 0;
    for (int i = 0; a->buf && i < n && i < SC_MAXF; i++) {
        uint16_t d = 0;
        if (fread(&d, 2, 1, f) != 1) break;
        a->delay[i] = d < 20 ? 20 : d;
        a->off[i] = ftell(f);
        if (fseek(f, fsz, SEEK_CUR) != 0) break;
        got++;
    }
    if (got < 1 || (opaque && !a->row)) { free(a->buf); free(a->row); free(a); fclose(f); return NULL; }
    a->f = f; a->w = w; a->h = h; a->n = got; a->loop = loop; a->cur = -1; a->scale = scale; a->opaque = opaque;
    return a;
}

static void sc_anim_read(ScAnim *a, int idx) {
    fseek(a->f, a->off[idx], SEEK_SET);
    if (a->opaque) {
        for (int y = 0; y < a->h; y++) {
            if (fread(a->row, 2, a->w, a->f) != (size_t)a->w) return;
            uint32_t *d = a->buf + (size_t)y * a->w;
            for (int x = 0; x < a->w; x++) {
                uint16_t p = a->row[x];
                d[x] = 0xff000000u | (((p >> 11) & 31) << 19) | (((p >> 5) & 63) << 10) | ((p & 31) << 3);
            }
        }
    } else if (fread(a->buf, 4, (size_t)a->w * a->h, a->f) != (size_t)a->w * a->h) return;
    a->cur = idx;
}

/* show the frame that belongs to time g_time (streamed: only one frame is ever in RAM) */
static void sc_anim_tick(ScAnim *a) {
    if (a->cur < 0) { sc_anim_read(a, 0); a->t0 = g_time; return; }
    if (g_reduce_motion) return;
    double left = a->delay[a->cur] - (g_time - a->t0) * 1000.0;
    if (left > 0) { if (left < sc_wait_ms) sc_wait_ms = left < 4 ? 4 : (int)left; return; }   /* redraw when the next frame is due, not 60 times a second */
    if (a->delay[a->cur] < sc_wait_ms) sc_wait_ms = a->delay[a->cur];
    int next = a->cur + 1;
    if (next >= a->n) {
        if (a->loop && a->loops + 1 >= a->loop) next = a->n - 1;
        else { next = 0; a->loops++; }
    }
    if (next != a->cur) sc_anim_read(a, next);
    a->t0 = g_time;
}

/* preview helper (scenehost.c only): jump straight to the frame at absolute time t (seconds) */
__attribute__((unused)) static void sc_anim_seek(ScAnim *a, double t) {
    long total = 0;
    for (int i = 0; i < a->n; i++) total += a->delay[i];
    long ms = total > 0 ? (long)(t * 1000.0) % total : 0;
    int idx = 0;
    for (; idx < a->n - 1 && ms >= a->delay[idx]; idx++) ms -= a->delay[idx];
    if (idx != a->cur) sc_anim_read(a, idx);
    a->t0 = g_time;
}

static void sc_free(Scene *s) {
    if (!s) return;
    for (int i = 0; i < s->n; i++) {
        if (s->L[i].shared) continue;
        free(s->L[i].px);
        if (s->L[i].an) { if (s->L[i].an->f) fclose(s->L[i].an->f); free(s->L[i].an->buf); free(s->L[i].an->row); free(s->L[i].an); }
    }
    free(s);
}

/* ---------- document ---------- */
static void sc_str(char *dst, size_t n, const char *v) {
    size_t i = 0;
    for (; v[i] && i + 1 < n; i++) {
        unsigned char c = (unsigned char)v[i];
        dst[i] = c == '_' ? ' ' : (c < 32 || c > 127 ? '?' : (char)c);
    }
    dst[i] = 0;
}
static int sc_enum(const char *v, const char *names) {      /* names: "a|b|c" */
    int idx = 0; size_t n = strlen(v);
    for (const char *p = names; *p; idx++) {
        const char *e = strchr(p, '|'); size_t len = e ? (size_t)(e - p) : strlen(p);
        if (len == n && !strncmp(p, v, n)) return idx;
        if (!e) break;
        p = e + 1;
    }
    return 0;
}

/* returns NULL (and leaves the current scene untouched) when the document or an asset is invalid */
static Scene *sc_load(const char *path) {
    FILE *f = fopen(path, "r");
    if (!f) return NULL;
    Scene *s = calloc(1, sizeof *s);
    if (s) { s->th = -1; s->tr = TR_DEPTH; s->trd = 450; }
    char line[1024];
    int ok = 0, bad = 0;
    while (s && fgets(line, sizeof line, f)) {
        char *save = NULL, *tok = strtok_r(line, " \r\n", &save);
        if (!tok) continue;
        if (!strcmp(tok, "pcscene1")) {
            ok = 1;
            while ((tok = strtok_r(NULL, " \r\n", &save)))
            {
                if (!strncmp(tok, "bg=", 3)) s->bg = (uint32_t)strtoul(tok + 3, NULL, 16);
                else if (!strncmp(tok, "vig=", 4)) s->vig = atoi(tok + 4) != 0;
                else if (!strncmp(tok, "dash=", 5)) s->dash = atoi(tok + 5) != 0;      /* theme dashboard over the backdrop */
                else if (!strncmp(tok, "da=", 3)) { int v = atoi(tok + 3); s->dasha = v < 0 ? 0 : (v > 255 ? 255 : v); }
                else if (!strncmp(tok, "scan=", 5)) s->scan = atoi(tok + 5) != 0;
                else if (!strncmp(tok, "rot=", 4)) s->rot = (int)clampf((float)atoi(tok + 4), 0, 3600);
                else if (!strncmp(tok, "rs=", 3)) s->resume = (int)clampf((float)atoi(tok + 3), 0, 3600);
                else if (!strncmp(tok, "trd=", 4)) s->trd = (int)clampf((float)atoi(tok + 4), 150, 1500);
                else if (!strncmp(tok, "tr=", 3)) { int v = atoi(tok + 3); s->tr = v == TR_MIX || (v >= 0 && v < TR_N) ? v : TR_DEPTH; }
                else if (!strncmp(tok, "tbg=", 4)) s->tbg = atoi(tok + 4) != 0;
                else if (!strncmp(tok, "ac=", 3)) { s->accent = (uint32_t)strtoul(tok + 3, NULL, 16) & 0xffffff; s->has_accent = 1; }
                else if (!strncmp(tok, "ts=", 3)) s->ts = (int)clampf((float)atoi(tok + 3), 0, 3);
                else if (!strncmp(tok, "th=", 3)) { int v = atoi(tok + 3); s->th = v >= 0 && v < NTHEME ? v : -1; }
            }
            continue;
        }
        if (!strcmp(tok, "S")) {                       /* S name=System dur=10 : the layers that follow belong to this screen */
            if (s->nscr < SC_MAXS) {
                int k = s->nscr++;
                s->scr[k].first = s->n; s->scr[k].dur = 0; snprintf(s->scr[k].name, sizeof s->scr[k].name, "Screen %d", k + 1);
                while ((tok = strtok_r(NULL, " \r\n", &save))) {
                    if (!strncmp(tok, "name=", 5)) sc_str(s->scr[k].name, sizeof s->scr[k].name, tok + 5);
                    else if (!strncmp(tok, "dur=", 4)) s->scr[k].dur = (int)clampf((float)atoi(tok + 4), 0, 3600);
                }
            }
            continue;
        }
        if (!strcmp(tok, "N")) {                       /* N KEY=New_title */
            char *kv = strtok_r(NULL, " \r\n", &save), *eq = kv ? strchr(kv, '=') : NULL;
            if (eq && s->nlb < LB_MAX && eq[1]) { *eq = 0; snprintf(s->lbk[s->nlb], sizeof s->lbk[0], "%s", kv); sc_str(s->lbv[s->nlb], sizeof s->lbv[0], eq + 1); s->nlb++; }
            continue;
        }
        if (strcmp(tok, "L") || s->n >= SC_MAXL) continue;
        ScLayer *l = &s->L[s->n];
        memset(l, 0, sizeof *l);
        l->op = 255; l->fg = 0xe8e6dd; l->ac = 0xc3d2a5; l->bga = 120; l->rad = 14; l->fs = 2; l->w = 240; l->h = 120;
        l->bc = 0xffffff; l->mx = 100;
        char file[96] = "";
        while ((tok = strtok_r(NULL, " \r\n", &save))) {
            char *eq = strchr(tok, '=');
            if (!eq) continue;
            *eq = 0;
            const char *k = tok, *v = eq + 1;
            if (!strcmp(k, "t")) l->type = sc_enum(v, "wall|img|anim|wid");
            else if (!strcmp(k, "f")) snprintf(file, sizeof file, "%s", v);
            else if (!strcmp(k, "x")) l->x = atoi(v);
            else if (!strcmp(k, "y")) l->y = atoi(v);
            else if (!strcmp(k, "w")) l->w = atoi(v);
            else if (!strcmp(k, "h")) l->h = atoi(v);
            else if (!strcmp(k, "op")) l->op = (int)clampf((float)atoi(v), 0, 255);
            else if (!strcmp(k, "scrim")) l->scrim = (int)clampf((float)atoi(v), 0, 255);
            else if (!strcmp(k, "k")) l->kind = sc_enum(v, "value|bar|spark|text|clock|gauge|sec");
            else if (!strcmp(k, "bw")) l->bw = (int)clampf((float)atoi(v), 0, 8);
            else if (!strcmp(k, "bc")) l->bc = (uint32_t)strtoul(v, NULL, 16);
            else if (!strcmp(k, "sh")) l->sh = (int)clampf((float)atoi(v), 0, 3);
            else if (!strcmp(k, "bl")) l->bl = (int)clampf((float)atoi(v), 0, 3);
            else if (!strcmp(k, "gl")) l->gl = (int)clampf((float)atoi(v), 0, 3);
            else if (!strcmp(k, "ez")) l->noease = v[0] == '0';
            else if (!strcmp(k, "mn")) l->mn = (float)atof(v);
            else if (!strcmp(k, "mx")) l->mx = (float)atof(v);
            else if (!strcmp(k, "tsh")) l->tsh = (int)clampf((float)atoi(v), 0, 3);
            else if (!strcmp(k, "fx")) l->fx = sc_enum(v, "none|glitch|pulse|blink|float|compute");
            else if (!strcmp(k, "fp")) l->fp = (int)clampf((float)atoi(v), 200, 60000);
            else if (!strcmp(k, "fd")) l->fd = (int)clampf((float)atoi(v), 50, 60000);
            else if (!strcmp(k, "s")) snprintf(l->sid, sizeof l->sid, "%s", v);
            else if (!strcmp(k, "sf")) l->surf = sc_enum(v, "none|glass|frost|solid|outline");
            else if (!strcmp(k, "fg")) l->fg = (uint32_t)strtoul(v, NULL, 16);
            else if (!strcmp(k, "ac")) l->ac = (uint32_t)strtoul(v, NULL, 16);
            else if (!strcmp(k, "bgc")) l->bgc = (uint32_t)strtoul(v, NULL, 16);
            else if (!strcmp(k, "bga")) l->bga = (int)clampf((float)atoi(v), 0, 255);
            else if (!strcmp(k, "rad")) l->rad = (int)clampf((float)atoi(v), 0, 80);
            else if (!strcmp(k, "fs")) l->fs = (int)clampf((float)atoi(v), 0, 3);
            else if (!strcmp(k, "dec")) l->dec = (int)clampf((float)atoi(v), 0, 2);
            else if (!strcmp(k, "al")) l->align = (int)clampf((float)atoi(v), 0, 2);
            else if (!strcmp(k, "lbl")) sc_str(l->label, sizeof l->label, v);
            else if (!strcmp(k, "unit")) sc_str(l->unit, sizeof l->unit, v);
            else if (!strcmp(k, "txt")) sc_str(l->txt, sizeof l->txt, v);
        }
        if (strchr(file, '/') || strchr(file, '\\') || strstr(file, "..")) { bad = 1; break; }   /* assets live next to the scene only */
        snprintf(l->file, sizeof l->file, "%s", file);
        if (file[0] && l->type != LT_WID)              /* the same file on another screen is loaded once */
            for (int q = 0; q < s->n; q++)
                if (s->L[q].type == l->type && !strcmp(s->L[q].file, file)) { l->px = s->L[q].px; l->pw = s->L[q].pw; l->ph = s->L[q].ph; l->an = s->L[q].an; l->bc = s->L[q].bc; l->shared = 1; break; }
        if (l->shared) { if (l->type == LT_ANIM) s->has_anim = 1; if (l->fx) s->has_anim = 1; s->n++; continue; }
        if (l->type == LT_WALL) { l->px = sc_load_pbi(file, &l->pw, &l->ph); if (!l->px) { bad = 1; break; } }
        else if (l->type == LT_IMG) {
            l->px = sc_load_pba(file, &l->pw, &l->ph); if (!l->px) { bad = 1; break; }
            unsigned long r = 0, g = 0, b = 0, n = 0;         /* the logo's own colour, used by the readout effect */
            for (int i = 0; i < l->pw * l->ph; i += 5) { uint32_t p = l->px[i]; if ((p >> 24) > 160) { r += (p >> 16) & 255; g += (p >> 8) & 255; b += p & 255; n++; } }
            l->bc = n ? (uint32_t)(((r / n) << 16) | ((g / n) << 8) | (b / n)) : 0xc3d2a5;
            if (((l->bc >> 16) & 255) + ((l->bc >> 8) & 255) + (l->bc & 255) < 150) l->bc = 0xc3d2a5;   /* a dark logo still gets readable numbers */
        }
        else if (l->type == LT_ANIM) { l->an = sc_open_anim(file); if (!l->an) { bad = 1; break; } s->has_anim = 1; }
        if (l->fx) s->has_anim = 1;                    /* timed effects need frames too */
        s->n++;
    }
    fclose(f);
    if (!s || !ok || bad) { if (s) { s->n = s->n < SC_MAXL ? s->n + 1 : s->n; sc_free(s); } return NULL; }
    if (s->nscr == 0) { s->nscr = 1; s->scr[0].first = 0; snprintf(s->scr[0].name, sizeof s->scr[0].name, "Screen"); }
    for (int k = 0; k < s->nscr; k++) s->scr[k].n = (k + 1 < s->nscr ? s->scr[k + 1].first : s->n) - s->scr[k].first;
    if (s->nscr > 1) s->has_anim = 1;                  /* rotation and cross-fades need frames */
    if (s->th >= 0) { cur_theme = s->th; th = &themes[cur_theme]; theme_hold = 1; }   /* the scene picks the starting theme; A still cycles */
    return s;
}

/* ---------- rendering ---------- */
static void sc_blit(const uint32_t *src, int sw, int sh, int ox, int oy, unsigned amul, int opaque) {
    for (int y = 0; y < sh; y++) {
        int py = oy + y; if (py < 0 || py >= H) continue;
        const uint32_t *s = src + (size_t)y * sw;
        int x0 = ox < 0 ? -ox : 0, x1 = ox + sw > W ? W - ox : sw;
        if (x1 <= x0) continue;
        uint32_t *d = bb + (size_t)py * W + ox;
        if (opaque && amul >= 255) { memcpy(d + x0, s + x0, sizeof(uint32_t) * (x1 - x0)); continue; }
        for (int x = x0; x < x1; x++) {
            unsigned a = (opaque ? 255 : (s[x] >> 24)) * amul / 255;
            if (a) d[x] = mix(d[x], s[x], a);
        }
    }
}

static void sc_blit_scaled(const uint32_t *src, int sw, int sh, int ox, int oy, int k) {
    for (int y = 0; y < sh * k; y++) {
        int py = oy + y; if (py < 0 || py >= H) continue;
        const uint32_t *s = src + (size_t)(y / k) * sw;
        uint32_t *d = bb + (size_t)py * W;
        for (int x = 0; x < sw * k; x++) { int px = ox + x; if (px >= 0 && px < W) d[px] = s[x / k]; }
    }
}

static void sc_panel(int x, int y, int w, int h, int r, uint32_t c, unsigned a) {
    if (r * 2 > h) r = h / 2;
    if (r * 2 > w) r = w / 2;
    for (int j = 0; j < h; j++) {
        int inset = 0, dy = j < r ? r - j : (j >= h - r ? j - (h - r - 1) : 0);
        if (dy > 0) { int dx = 0; while (dx < r && (r - dx) * (r - dx) + dy * dy > r * r) dx++; inset = dx; }
        rect(x + inset, y + j, w - 2 * inset, 1, c, a);
    }
}
static int sc_inset(int j, int h, int r) {
    int dy = j < r ? r - j : (j >= h - r ? j - (h - r - 1) : 0), dx = 0;
    if (dy <= 0) return 0;
    while (dx < r && (r - dx) * (r - dx) + dy * dy > r * r) dx++;
    return dx;
}
/* continuous rounded outline, t px thick (follows the same corner curve as sc_panel) */
static void sc_border(int x, int y, int w, int h, int r, uint32_t c, unsigned a, int t) {
    if (r * 2 > h) r = h / 2;
    if (r * 2 > w) r = w / 2;
    for (int j = 0; j < h; j++) {
        int in = sc_inset(j, h, r);
        if (j < t || j >= h - t) { rect(x + in, y + j, w - 2 * in, 1, c, a); continue; }
        int ew = t;
        if (j < r) { int d = in - sc_inset(j + 1, h, r) + 1; if (d > ew) ew = d; }
        else if (j >= h - r) { int d = in - sc_inset(j - 1, h, r) + 1; if (d > ew) ew = d; }
        rect(x + in, y + j, ew, 1, c, a);
        rect(x + w - in - ew, y + j, ew, 1, c, a);
    }
}

/* real backdrop blur for glass panels: the region is averaged down 4x, box-blurred and scaled back up
   inside the panel's rounded shape. Cost is proportional to the panel area only (a 400x192 panel is
   ~77k pixels read + written per frame), so it is affordable on the Brick. */
#define SC_BK 4
#define SC_BW (W / SC_BK + 2)
#define SC_BH (H / SC_BK + 2)
static void sc_blur(int x, int y, int w, int h, int r, int lvl) {
    static uint8_t A[3][SC_BW * SC_BH], B[3][SC_BW * SC_BH];
    int x0 = x < 0 ? 0 : x, y0 = y < 0 ? 0 : y, x1 = x + w > W ? W : x + w, y1 = y + h > H ? H : y + h;
    if (x1 - x0 < SC_BK * 2 || y1 - y0 < SC_BK * 2 || lvl < 1) return;
    if (r * 2 > h) r = h / 2;
    if (r * 2 > w) r = w / 2;
    int cw = (x1 - x0 + SC_BK - 1) / SC_BK, ch = (y1 - y0 + SC_BK - 1) / SC_BK;
    for (int cy = 0; cy < ch; cy++)
        for (int cx = 0; cx < cw; cx++) {
            unsigned sr = 0, sg = 0, sb = 0, n = 0;
            for (int j = 0; j < SC_BK; j++) {
                int py = y0 + cy * SC_BK + j; if (py >= y1) break;
                const uint32_t *s = bb + (size_t)py * W;
                for (int i = 0; i < SC_BK; i++) {
                    int px = x0 + cx * SC_BK + i; if (px >= x1) break;
                    uint32_t p = s[px]; sr += (p >> 16) & 255; sg += (p >> 8) & 255; sb += p & 255; n++;
                }
            }
            int o = cy * cw + cx;
            A[0][o] = (uint8_t)(sr / n); A[1][o] = (uint8_t)(sg / n); A[2][o] = (uint8_t)(sb / n);
        }
    uint8_t (*src)[SC_BW * SC_BH] = A, (*dst)[SC_BW * SC_BH] = B;
    for (int pass = 0; pass < lvl * 2; pass++) {
        for (int c = 0; c < 3; c++)
            for (int cy = 0; cy < ch; cy++)
                for (int cx = 0; cx < cw; cx++) {
                    unsigned sum = 0, n = 0;
                    for (int j = -1; j <= 1; j++) {
                        int yy = cy + j; if (yy < 0 || yy >= ch) continue;
                        for (int i = -1; i <= 1; i++) { int xx = cx + i; if (xx < 0 || xx >= cw) continue; sum += src[c][yy * cw + xx]; n++; }
                    }
                    dst[c][cy * cw + cx] = (uint8_t)(sum / n);
                }
        uint8_t (*t)[SC_BW * SC_BH] = src; src = dst; dst = t;
    }
    for (int py = y0; py < y1; py++) {
        int in = sc_inset(py - y, h, r);
        int a = x + in < x0 ? x0 : x + in, b = x + w - in > x1 ? x1 : x + w - in;
        int v = ((py - y0) * 2 + 1 - SC_BK) * 256 / (2 * SC_BK); if (v < 0) v = 0;
        int iy = v >> 8, fy = v & 255, iy1 = iy + 1 < ch ? iy + 1 : ch - 1;
        if (iy >= ch) { iy = iy1 = ch - 1; fy = 0; }
        uint32_t *d = bb + (size_t)py * W;
        for (int px = a; px < b; px++) {
            int u = ((px - x0) * 2 + 1 - SC_BK) * 256 / (2 * SC_BK); if (u < 0) u = 0;
            int ix = u >> 8, fx = u & 255, ix1 = ix + 1 < cw ? ix + 1 : cw - 1;
            if (ix >= cw) { ix = ix1 = cw - 1; fx = 0; }
            unsigned out[3];
            for (int c = 0; c < 3; c++) {
                unsigned top = src[c][iy * cw + ix] * (256 - fx) + src[c][iy * cw + ix1] * fx;
                unsigned bot = src[c][iy1 * cw + ix] * (256 - fx) + src[c][iy1 * cw + ix1] * fx;
                out[c] = (top * (256 - fy) + bot * fy) >> 16;
            }
            d[px] = 0xff000000u | (out[0] << 16) | (out[1] << 8) | out[2];
        }
    }
}

/* soft drop shadow: a few expanding translucent rounded rects below the panel */
static void sc_shadow(int x, int y, int w, int h, int r, int lvl) {
    int n = 4 * lvl, off = 2 + 2 * lvl;
    for (int i = n; i >= 1; i--) sc_panel(x - i, y - i + off, w + 2 * i, h + 2 * i, r + i, 0x000000, 9);
}

/* 270 degree ring gauge, anti-aliased by distance to the ring's centre line */
static void sc_ring(int cx, int cy, int R, int t, float pct, uint32_t c) {
    float rm = R - t / 2.0f, half = t / 2.0f, lim = clampf(pct, 0, 1) * 270.0f;
    for (int py = cy - R - 1; py <= cy + R + 1; py++) {
        if (py < 0 || py >= H) continue;
        uint32_t *d = bb + (size_t)py * W;
        for (int px = cx - R - 1; px <= cx + R + 1; px++) {
            if (px < 0 || px >= W) continue;
            float dx = (float)(px - cx), dy = (float)(py - cy);
            float cov = half + 0.5f - fabsf(sqrtf(dx * dx + dy * dy) - rm);
            if (cov <= 0) continue;
            float ang = atan2f(dy, dx) * 57.29578f - 135.0f;
            while (ang < 0) ang += 360.0f;
            if (ang > 270.0f) continue;
            if (cov > 1) cov = 1;
            if (ang <= lim) d[px] = mix(d[px], c, (unsigned)(cov * 255));
            else d[px] = mix(d[px], 0xffffff, (unsigned)(cov * 34));
        }
    }
}

/* sensor id -> value; 0 = not available right now (shown honestly as "--") */
static int sc_sensor(const char *id, float *v) {
    if (!g_live) return 0;
#define SCS(name, cond, val) if (!strcmp(id, name)) { if (!(cond)) return 0; *v = (float)(val); return 1; }
    SCS("cpu", 1, st.cpu) SCS("cput", st.cput >= 0, st.cput) SCS("cpuf", st.cpuf > 0, st.cpuf)
    SCS("gpu", st.gpu >= 0, st.gpu) SCS("gput", st.gput >= 0, st.gput) SCS("gpuw", st.gpuw >= 0, st.gpuw)
    SCS("cpuw", st.cpuw >= 0, st.cpuw) SCS("sysw", st.sysw >= 0, st.sysw)
    SCS("vram", st.vram_t > 0, st.vram_u / st.vram_t * 100) SCS("vramu", st.vram_t > 0, st.vram_u)
    SCS("ram", st.ram_t > 0, st.ram_u / st.ram_t * 100) SCS("ramu", st.ram_t > 0, st.ram_u)
    SCS("pump", st.pump >= 0, st.pump) SCS("wtemp", st.wtemp >= 0, st.wtemp) SCS("flow", st.flow >= 0, st.flow)
    SCS("gpufan", st.gpufan >= 0, st.gpufan) SCS("dn", 1, st.dn / 1048576.0) SCS("up", 1, st.up / 1048576.0)
#undef SCS
    return 0;
}

static void sc_text_al(int fi, int x, int w, int y, int al, uint32_t c, const char *s) {
    if (al == 1) text_c(fi, x + w / 2, y, c, s);
    else if (al == 2) text_r(fi, x + w, y, c, s);
    else text(fi, x, y, c, s);
}

static void sc_widget(ScLayer *l) {
    static const int numfont[4] = { F_M, F_C, F_N, F_XL };
    int x = l->x, y = l->y, w = l->w, h = l->h, p = 14;
    if (l->sh && l->surf != SF_NONE && l->surf != SF_OUTLINE) sc_shadow(x, y, w, h, l->rad, l->sh);
    if (l->bl && (l->surf == SF_GLASS || l->surf == SF_FROST)) sc_blur(x, y, w, h, l->rad, l->bl);
    if (l->surf == SF_GLASS || l->surf == SF_FROST) {
        /* translucent glass: real backdrop blur is too costly per frame on this SoC, so this is the
           lightweight fallback (tint + rim light) */
        sc_panel(x, y, w, h, l->rad, l->bgc, l->surf == SF_FROST ? (unsigned)(l->bga + 60 > 255 ? 255 : l->bga + 60) : (unsigned)l->bga);
        /* soft top sheen that fades out, then a thin rim light */
        int sheen = h / 3, rr = l->rad * 2 > h ? h / 2 : l->rad;
        for (int j = 1; j < sheen; j++) {
            int in = sc_inset(j, h, rr);
            rect(x + in, y + j, w - 2 * in, 1, 0xffffff, (unsigned)((l->surf == SF_FROST ? 22 : 13) * (sheen - j) / sheen));
        }
        sc_border(x, y, w, h, l->rad, 0xffffff, 44, 1);
    } else if (l->surf == SF_SOLID) sc_panel(x, y, w, h, l->rad, l->bgc, 255);
    else if (l->surf == SF_OUTLINE) sc_border(x, y, w, h, l->rad, l->ac, 255, 2);
    if (l->bw) sc_border(x, y, w, h, l->rad, l->bc, 255, l->bw);

    int nf = numfont[l->fs];
    float span = l->mx > l->mn ? l->mx - l->mn : 100.0f;
    float v = 0;
    int have = l->sid[0] ? sc_sensor(l->sid, &v) : 0;
    if (have) { float d = v - l->cur; l->cur = (l->noease || (d > -0.02f && d < 0.02f)) ? v : l->cur + d * a_k; if (l->cur != v) a_busy = 1; }
    const char *num = have ? fmt("%.*f", l->dec, l->cur) : "--";
    /* a reading in its danger zone is red wherever it is shown (same rule as the PLAN K blocks) */
    int hot = have && hot_reading(l->sid, v);
    uint32_t fgc = hot ? C_HOT : l->fg, acc = hot ? C_HOT : l->ac;
    int ix = x + p, iw = w - 2 * p;

    if (l->kind == WK_SEC) {
        int in = l->surf == SF_NONE ? 0 : 18, sx = x + in, sw = w - 2 * in, sy = y + (in ? 6 : 0);
        const char *id = l->sid;
        g_sec_label = l->label;
        if (!strcmp(id, "header")) sec_header(sx, sy, sw, g_live);
        else if (!strcmp(id, "footer")) sec_footer(sx, sy, sw);
        else if (!strcmp(id, "rule")) pk_rule(x, y + h / 2, w);
        else if (!strcmp(id, "cpu")) sec_cpu(sx, sy, sw);
        else if (!strcmp(id, "gpu")) sec_gpu(sx, sy, sw);
        else if (!strcmp(id, "ram")) sec_ram(sx, sy, sw);
        else if (!strcmp(id, "net")) sec_net(sx, sy, sw);
        else if (!strcmp(id, "drives")) sec_drives(sx, sy, sw);
        else if (!strcmp(id, "pump")) sec_pump(sx, sy, sw);
        else if (!strcmp(id, "coolant")) sec_coolant(sx, sy, sw);
        else if (!strcmp(id, "fans")) sec_fans(sx, sy, sw, h - (in ? 12 : 0));
        else if (!strcmp(id, "claude")) sec_claude(sx, sy, sw);
        else if (!strcmp(id, "media")) sec_media(sx, sy, sw, h - (in ? 12 : 0));
        else if (!strcmp(id, "custom")) sec_custom(sx, sy, sw, h - (in ? 12 : 0));
        else if (!strcmp(id, "power")) sec_power(sx, sy, sw);
        g_sec_label = NULL;
        return;
    }
    switch (l->kind) {
    case WK_VALUE: {
        if (l->label[0]) sc_text_al(F_S, ix, iw, y + p + 18, l->align, l->ac, l->label);
        int by = y + h - p - 4;
        if (l->unit[0] && have) {
            int nw = text_w(nf, num), uw = text_w(F_M, l->unit) + 8;
            int sx = l->align == 1 ? ix + (iw - nw - uw) / 2 : (l->align == 2 ? ix + iw - nw - uw : ix);
            int ex = text(nf, sx, by, fgc, num);
            text(F_M, ex + 8, by, l->ac, l->unit);
        } else sc_text_al(nf, ix, iw, by, l->align, have ? fgc : l->ac, num);
        break; }
    case WK_BAR: {
        if (l->label[0]) text(F_S, ix, y + p + 18, l->ac, l->label);
        text_r(F_M, ix + iw, y + p + 22, have ? fgc : l->ac, have ? fmt("%s%s", num, l->unit) : "--");
        bar(ix, y + h - p - 20, iw, 20, have ? clampf((l->cur - l->mn) / span * 100.0f, 0, 100) : 0, acc);
        break; }
    case WK_GAUGE: {
        static const int px_of[4] = { 30, 38, 60, 104 };
        int top = y + p + (l->label[0] ? 26 : 0);
        int R = (int)((y + h - p - top) / 1.71f);
        if (R > iw / 2) R = iw / 2;
        if (R < 16) break;
        int cx = x + w / 2, cy = top + R, t = R / 6 < 6 ? 6 : R / 6;
        if (l->label[0]) text_c(F_S, cx, y + p + 18, l->ac, l->label);
        sc_ring(cx, cy, R, t, have ? (l->cur - l->mn) / span : 0, acc);
        text_c(nf, cx, cy + px_of[l->fs] / 4, have ? fgc : l->ac, num);
        if (l->unit[0] && have) text_c(F_S, cx, cy + R * 707 / 1000 + 4, l->ac, l->unit);
        break; }
    case WK_SPARK: {
        if (l->label[0]) text(F_S, ix, y + p + 18, l->ac, l->label);
        text_r(F_M, ix + iw, y + p + 22, have ? fgc : l->ac, have ? fmt("%s%s", num, l->unit) : "--");
        const float *hist = !strcmp(l->sid, "cpu") ? h_cpu : !strcmp(l->sid, "gpu") ? h_gpu : !strcmp(l->sid, "ram") ? h_ram :
                            !strcmp(l->sid, "pump") ? h_pump : !strcmp(l->sid, "wtemp") ? h_wtemp : NULL;
        if (hist && h > 80) spark(ix, y + p + 34, iw, h - 2 * p - 34, hist, l->ac, 0, !strcmp(l->sid, "pump") ? 5000 : 100);
        break; }
    case WK_TEXT:
        sc_text_al(nf, ix, iw, y + h - p - 4, l->align, l->fg, l->txt);
        break;
    case WK_CLOCK:
        sc_text_al(nf, ix, iw, y + h - p - 4, l->align, l->fg, st.clock[0] ? st.clock : "--:--");
        break;
    }
}

/* image / logo layer with an optional timed effect: it plays for fd ms at the start of every fp ms */
static void sc_rows(const ScLayer *l, int y0, int y1, int dx, int dy, unsigned amul, uint32_t keep) {
    for (int y = y0; y < y1 && y < l->ph; y++) {
        int py = l->y + dy + y; if (py < 0 || py >= H) continue;
        const uint32_t *s = l->px + (size_t)y * l->pw;
        for (int x = 0; x < l->pw; x++) {
            int px = l->x + dx + x; if (px < 0 || px >= W) continue;
            unsigned a = (s[x] >> 24) * amul / 255;
            if (a) { uint32_t *d = bb + (size_t)py * W + px; *d = mix(*d, s[x] & keep, a); }
        }
    }
}
/* the picture's outline in one colour: what its shadow and glow are made of (alpha comes from the picture) */
static void sc_silhouette(const ScLayer *l, int dx, int dy, uint32_t c, unsigned amul) {
    for (int y = 0; y < l->ph; y++) {
        int py = l->y + dy + y; if (py < 0 || py >= H) continue;
        const uint32_t *s = l->px + (size_t)y * l->pw;
        for (int x = 0; x < l->pw; x++) {
            int px = l->x + dx + x; if (px < 0 || px >= W) continue;
            unsigned a = (s[x] >> 24) * amul / 255;
            if (a) bb[(size_t)py * W + px] = mix(bb[(size_t)py * W + px], c, a);
        }
    }
}
/* lifts a logo off a busy backdrop; drawn under the picture, so it never covers telemetry more than the logo does */
static void sc_image_under(const ScLayer *l) {
    unsigned op = (unsigned)l->op;
    if (l->gl) {
        /* three rings of sixteen faint copies: reads as a soft halo, not as a second outline */
        for (int ring = 1; ring <= 3; ring++) {
            double r = (1.5 + l->gl * 1.6) * ring / 1.5;
            for (int i = 0; i < 16; i++) {
                double an = (i + (ring & 1) * 0.5) * 0.39269908;
                sc_silhouette(l, (int)lround(cos(an) * r), (int)lround(sin(an) * r), l->bc, op * (unsigned)(26 - ring * 6) / 255);
            }
        }
    }
    if (l->sh) { sc_silhouette(l, 0, 1 + l->sh * 2, 0x000000, op * 120 / 255); sc_silhouette(l, 0, l->sh, 0x000000, op * 90 / 255); }
}
static void sc_image(ScLayer *l) {
    unsigned op = (unsigned)l->op;
    if (l->sh || l->gl) sc_image_under(l);
    if (!l->fx || g_reduce_motion) { sc_blit(l->px, l->pw, l->ph, l->x, l->y, op, 0); return; }
    int per = l->fp < 200 ? 3000 : l->fp, dur = l->fd < 50 || l->fd > per ? per : l->fd;
    double ms = fmod(g_time * 1000.0, (double)per);
    if (ms >= dur) {                                   /* resting: plain image, wake when the next burst starts */
        sc_blit(l->px, l->pw, l->ph, l->x, l->y, op, 0);
        int left = (int)(per - ms); if (left < 4) left = 4;
        if (left < sc_wait_ms) sc_wait_ms = left;
        return;
    }
    if (sc_wait_ms > 40) sc_wait_ms = 40;
    double ph = ms / dur;                              /* 0..1 through the burst */
    switch (l->fx) {
    case 1: {                                          /* glitch: torn bands, colour fringes, dropped frames */
        unsigned r = (unsigned)(g_time * 1000.0 / 70.0) * 2654435761u + (unsigned)l->x * 97u + (unsigned)l->y;
        #define SC_RND() (r = r * 1664525u + 1013904223u, (r >> 16) & 0x7fff)
        if (SC_RND() % 9 == 0) break;                  /* one frame in nine vanishes */
        for (int y = 0; y < l->ph;) {
            int bh = 3 + (int)(SC_RND() % 22), dx = SC_RND() % 5 < 2 ? (int)(SC_RND() % 37) - 18 : 0;
            if (dx) {
                sc_rows(l, y, y + bh, dx - 5, 0, op * 3 / 5, 0xffff0000u);
                sc_rows(l, y, y + bh, dx + 5, 0, op * 3 / 5, 0xff00ffffu);
            }
            sc_rows(l, y, y + bh, dx, 0, op, 0xffffffffu);
            y += bh;
        }
        #undef SC_RND
        break; }
    case 2:                                            /* pulse: breathe down to 30 % and back */
        sc_blit(l->px, l->pw, l->ph, l->x, l->y, (unsigned)(op * (0.65 + 0.35 * cos(ph * 6.2831853))), 0);
        break;
    case 3:                                            /* blink: hard on / off */
        if (((int)(ms / 110)) % 2 == 0) sc_blit(l->px, l->pw, l->ph, l->x, l->y, op, 0);
        break;
    case 4:                                            /* float: drift up and down */
        sc_rows(l, 0, l->ph, 0, (int)lround(sin(ph * 6.2831853) * 8.0), op, 0xffffffffu);
        break;
    default: {                                         /* compute: measuring guides and small numbers that keep changing */
        unsigned r = (unsigned)(g_time * 1000.0 / 130.0) * 2654435761u + (unsigned)l->x * 131u + (unsigned)l->y * 7u;
        #define SC_RND() (r = r * 1664525u + 1013904223u, (r >> 16) & 0x7fff)
        int x0 = l->x - 8, y0 = l->y - 8, w = l->pw + 16, h = l->ph + 16, cx = l->x + l->pw / 2, cy = l->y + l->ph / 2;
        uint32_t gc = 0x858b87, nc = l->bc;
        if (SC_RND() % 6 == 0) {                       /* now and then the mark itself tears for one frame */
            int ty = (int)(SC_RND() % (unsigned)(l->ph > 12 ? l->ph - 10 : 1)), dx = (int)(SC_RND() % 21) - 10;
            sc_rows(l, 0, ty, 0, 0, op, 0xffffffffu); sc_rows(l, ty, ty + 10, dx, 0, op, 0xffffffffu); sc_rows(l, ty + 10, l->ph, 0, 0, op, 0xffffffffu);
        } else sc_blit(l->px, l->pw, l->ph, l->x, l->y, op, 0);
        rect(x0, y0, w, 1, gc, 120); rect(x0, y0 + h - 1, w, 1, gc, 120); rect(x0, y0, 1, h, gc, 120); rect(x0 + w - 1, y0, 1, h, gc, 120);
        for (int i = x0 - 14; i < x0 + w + 14; i += 8) rect(i, cy, 4, 1, gc, 110);          /* dashed centre lines */
        for (int i = y0 - 14; i < y0 + h + 14; i += 8) rect(cx, i, 1, 4, gc, 110);
        rect(x0, l->y + (int)(ph * l->ph), w, 1, nc, 170);                                   /* scan line */
        int sx[4] = { x0, x0 + w + 6, x0 + w / 2, x0 - 4 }, sy[4] = { y0 - 6, cy - 4, y0 + h + 22, y0 + h + 22 };
        for (int k = 0; k < 4; k++) {
            unsigned a = SC_RND(), b = SC_RND();
            if (a % 4 == 0) continue;                  /* each readout pops in and out */
            char t[20];
            switch (k) {
            case 0: snprintf(t, sizeof t, "%u.%uX", 1 + a % 3, b % 10); break;
            case 1: snprintf(t, sizeof t, "0x%04X", (a ^ (b << 3)) & 0xffff); break;
            case 2: snprintf(t, sizeof t, "%u.%02u", a % 100, b % 100); break;
            default: snprintf(t, sizeof t, "X/%u", 2 + a % 7); break;
            }
            int tw = text_w(F_S, t), tx = k == 3 ? sx[k] - tw : sx[k];
            if (tx + tw > W - 4) tx = W - 4 - tw; if (tx < 4) tx = 4;
            int ty = sy[k]; if (ty < 22) ty = 22; if (ty > H - 6) ty = H - 6;
            text(F_S, tx, ty, k == 1 ? gc : nc, t);
        }
        #undef SC_RND
        break; }
    }
}

/* ---------- one screen giving way to the next ----------
 * When this runs the incoming screen is already drawn in full in bb, and sc_prev holds the last frame of the
 * screen being left. Each effect rebuilds bb from those two pictures for the progress a (0 = just started,
 * 1 = done). dir +1: the new screen is the next one (it arrives from the right), -1: the previous one.
 * Nothing here depends on the clock or on chance: the same a (and, for Glitch, the same sc_tr_seed) always gives
 * the same picture. */
static inline uint32_t sc_lerp(uint32_t a, uint32_t b, unsigned t) {        /* t 0..256: a -> b */
    uint32_t rb = (((a & 0xff00ffu) * (256 - t) + (b & 0xff00ffu) * t) >> 8) & 0xff00ffu;
    uint32_t g = (((a & 0x00ff00u) * (256 - t) + (b & 0x00ff00u) * t) >> 8) & 0x00ff00u;
    return 0xff000000u | rb | g;
}
static inline uint32_t sc_dim(uint32_t p, unsigned k) {                      /* k 0..256: black -> p */
    return 0xff000000u | ((((p & 0xff00ffu) * k) >> 8) & 0xff00ffu) | ((((p & 0x00ff00u) * k) >> 8) & 0x00ff00u);
}
static inline unsigned sc_hash(unsigned x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
static double sc_ease_out(double a) { double m = 1 - a; return 1 - m * m * m; }
static double sc_ease_io(double a) { return a < 0.5 ? 4 * a * a * a : 1 - (2 - 2 * a) * (2 - 2 * a) * (2 - 2 * a) / 2; }

static void sc_transition(int kind, double a, int dir, uint32_t accent) {
    const size_t all = sizeof(uint32_t) * W * H;
    if (a < 0) a = 0; if (a > 1) a = 1;
    switch (kind) {
    default:
    case TR_SLIDE: {
        /* The screens move as one strip: the one we leave goes out as the new one comes in beside it. */
        int in = (int)(W * sc_ease_out(a) + 0.5);              /* how much of the new screen is in view */
        if (in < 0) in = 0; if (in > W) in = W;
        for (int y = 0; y < H; y++) {
            uint32_t *row = bb + (size_t)y * W; const uint32_t *old = sc_prev + (size_t)y * W;
            if (dir >= 0) {                                    /* old | new, moving left */
                memmove(row + (W - in), row, sizeof(uint32_t) * (size_t)in);
                memcpy(row, old + in, sizeof(uint32_t) * (size_t)(W - in));
            } else {                                           /* new | old, moving right */
                memmove(row, row + (W - in), sizeof(uint32_t) * (size_t)in);
                memcpy(row + in, old, sizeof(uint32_t) * (size_t)(W - in));
            }
        }
        break; }
    case TR_DEPTH: {
        /* The new screen slides over the old one, which stays behind it: it drifts a quarter of the way, goes
           dark, and carries the soft shadow of the screen arriving on top. */
        double e = sc_ease_out(a);
        int in = (int)(W * e + 0.5); if (in < 0) in = 0; if (in > W) in = W;
        int shift = in / 4, rest = W - in;
        unsigned k = 256 - (unsigned)(166 * e);
        const int SH = 36;                                     /* width of the shadow; it thins out to nothing, no edge */
        const int sd = 160 * (in < SH ? in : SH) / SH;         /* its depth: none before the new screen is in view, so the first frame is the old screen untouched */
        for (int y = 0; y < H; y++) {
            uint32_t *row = bb + (size_t)y * W; const uint32_t *old = sc_prev + (size_t)y * W;
            if (dir >= 0) {
                memmove(row + rest, row, sizeof(uint32_t) * (size_t)in);
                const uint32_t *src = old + shift;
                int flat = rest - SH; if (flat < 0) flat = 0;
                for (int x = 0; x < flat; x++) row[x] = sc_dim(src[x], k);
                for (int x = flat; x < rest; x++) { int u = SH - (rest - x); row[x] = sc_dim(src[x], k * (unsigned)(256 - sd * u * u / (SH * SH)) >> 8); }
            } else {
                memmove(row, row + rest, sizeof(uint32_t) * (size_t)in);
                int flat = in + SH; if (flat > W) flat = W;
                for (int x = in; x < flat; x++) { int u = SH - (x - in + 1); row[x] = sc_dim(old[x - shift], k * (unsigned)(256 - sd * u * u / (SH * SH)) >> 8); }
                for (int x = flat; x < W; x++) row[x] = sc_dim(old[x - shift], k);
            }
        }
        break; }
    case TR_FADE: {
        unsigned t = (unsigned)(256 * sc_ease_io(a) + 0.5);
        for (size_t i = 0; i < (size_t)W * H; i++) bb[i] = sc_lerp(sc_prev[i], bb[i], t);
        break; }
    case TR_ZOOM: {
        /* Depth instead of sideways movement. Going forward, the screen we leave sinks back - it shrinks towards
           the middle and thins out quickly - and the new one already lies under it, a little darker until it is
           alone. Going back shows the same pictures in the opposite order: the screen we return to comes up from
           behind to full size. Both directions keep their own clock, so something is seen to happen from the first
           frame to the last. Only the picture that changes size is resampled (nearest neighbour, walked in 16.16 steps: at
           this speed the eye cannot tell); its border melts into the picture underneath over a few pixels.
           Each row is first fetched at its new size and then mixed in one plain pass, which the Brick's
           processor does several pixels at a time. */
        double p = a * (1.4 - 0.4 * a);                                /* under way from the first frame, a little slower at the end */
        const uint32_t *nr, *bg;                                       /* the picture that changes size; the one underneath */
        double q;                                                      /* 0: full size and solid .. 1: small and gone */
        if (dir >= 0) { nr = sc_prev; bg = bb; q = p; }
        else { memcpy(sc_tmp, bb, all); nr = sc_tmp; bg = sc_prev; q = 1 - p; }
        double so = 1 - 0.16 * q;
        unsigned kd = 256 - (unsigned)(102 * (1 - q * q) + 0.5);       /* the picture underneath: 60 % bright .. full, still rising at the end */
        unsigned wo = (unsigned)(256 * (1 - q) * sqrt(sqrt(1 - q)) + 0.5);  /* how solid the moving picture still is: (1-q)^1.25 */
        unsigned kin = kd * (256 - wo) >> 8;                           /* share of the picture underneath where the other covers it */
        unsigned step = (unsigned)(65536.0 / so + 0.5);
        int x0 = (int)(W / 2.0 * (1 - so) + 0.5), y0 = (int)(H / 2.0 * (1 - so) + 0.5);
        int cw = (int)(((unsigned long long)W << 16) / step), chh = (int)(((unsigned long long)H << 16) / step);   /* what it covers now */
        if (x0 + cw > W) cw = W - x0; if (y0 + chh > H) chh = H - y0;
        int F = y0 < 10 ? y0 : 10;                                     /* soft border; none while it still fills the screen */
        if (2 * F > cw) F = cw / 2;
        static uint32_t zl[W];
        for (int y = 0; y < H; y++) {
            uint32_t *row = bb + (size_t)y * W; const uint32_t *under = bg + (size_t)y * W;
            if (y < y0 || y >= y0 + chh) { for (int x = 0; x < W; x++) row[x] = sc_dim(under[x], kd); continue; }
            const uint32_t *orow = nr + (size_t)(((unsigned long long)(y - y0) * step) >> 16) * W;
            unsigned fx = 0;
            for (int x = 0; x < cw; x++, fx += step) zl[x] = orow[fx >> 16];
            int wy = y - y0 < y0 + chh - 1 - y ? y - y0 : y0 + chh - 1 - y;     /* rows to the nearer edge */
            int soft = wy < F ? cw : F;                                         /* pixels at each end that are part of the border */
            for (int x = 0; x < x0; x++) row[x] = sc_dim(under[x], kd);
            uint32_t *mid = row + x0; const uint32_t *um = under + x0;
            for (int x = soft; x < cw - soft; x++) mid[x] = sc_dim(um[x], kin) + (sc_dim(zl[x], wo) & 0xffffffu);
            for (int end = 0; end < 2; end++) {                                 /* the border: left end, then right end */
                int xa = end ? (cw - soft > soft ? cw - soft : soft) : 0, xb = end ? cw : (soft < cw ? soft : cw);
                for (int x = xa; x < xb; x++) {
                    int wx = x < cw - 1 - x ? x : cw - 1 - x, w = wx < wy ? wx : wy;
                    unsigned o = wo * (unsigned)(w + 1) / (unsigned)(F + 1);
                    mid[x] = sc_dim(um[x], kd * (256 - o) >> 8) + (sc_dim(zl[x], o) & 0xffffffu);
                }
            }
            for (int x = x0 + cw; x < W; x++) row[x] = sc_dim(under[x], kd);
        }
        break; }
    case TR_SWEEP: {
        /* A slanted edge crosses the screen with a line of the accent colour riding on it; the new screen is
           behind the edge, the old one ahead of it, and the two melt into each other across the edge. It is
           under way from the first frame and slows a little towards the end. */
        const int B = 110, S = 190, G = 13;                    /* width of the soft edge, slant over the full height, glow of the line */
        double e = a * (1.5 - 0.5 * a);
        double travel = W + B + S;
        for (int y = 0; y < H; y++) {
            uint32_t *row = bb + (size_t)y * W; const uint32_t *old = sc_prev + (size_t)y * W;
            /* c8: the middle of the edge on this row in eighths of a pixel, so that the line does not move in
               steps from row to row; new screen on the side the edge has passed */
            int c8 = dir >= 0 ? (int)((W + B / 2 + S - travel * e) * 8) - S * 8 * y / H : (int)((-B / 2 - S + travel * e) * 8) + S * 8 * y / H;
            int c = c8 >= 0 ? c8 / 8 : -((-c8 + 7) / 8);
            int lo = c - B / 2, hi = c + B / 2;
            int l = lo < 0 ? 0 : (lo > W ? W : lo), h = hi < 0 ? 0 : (hi > W ? W : hi);
            if (dir >= 0) { if (l > 0) memcpy(row, old, sizeof(uint32_t) * (size_t)l); }                /* old on the left */
            else if (h < W) memcpy(row + h, old + h, sizeof(uint32_t) * (size_t)(W - h));                /* old on the right */
            for (int x = l; x < h; x++) {
                unsigned t = (unsigned)((x - lo) * 256 / B);                   /* 0 at lo .. 256 at hi */
                uint32_t p = dir >= 0 ? sc_lerp(old[x], row[x], t) : sc_lerp(row[x], old[x], t);
                int d8 = x * 8 - c8; if (d8 < 0) d8 = -d8;
                if (d8 < G * 8) { unsigned u = (unsigned)(G * 8 - d8); p = sc_lerp(p, accent, u * u * 235 / (unsigned)(G * 8 * G * 8)); }
                row[x] = p;
            }
        }
        break; }
    case TR_BLINDS: {
        /* Eight upright panels, one after the other from the side the change comes from; in each panel the new
           screen pushes the old one out, downwards in one panel and upwards in the next. */
        enum { NB = 8 };
        const int bw = W / NB;
        const double lag = 0.55;                               /* the last panel starts this much later than the first */
        memcpy(sc_tmp, bb, all);
        for (int i = 0; i < NB; i++) {
            int order = dir >= 0 ? NB - 1 - i : i;
            double p = (a * (1 + lag) - lag * order / (NB - 1));
            p = p < 0 ? 0 : (p > 1 ? 1 : p);
            int off = (int)(H * sc_ease_out(p) + 0.5);         /* rows of the new screen in view in this panel */
            int x0 = i * bw, wd = i == NB - 1 ? W - x0 : bw;
            for (int y = 0; y < H; y++) {
                const uint32_t *src;
                if (i & 1) src = y >= H - off ? sc_tmp + (size_t)(y - (H - off)) * W : sc_prev + (size_t)(y + off) * W;      /* pushed up */
                else src = y < off ? sc_tmp + (size_t)(y + H - off) * W : sc_prev + (size_t)(y - off) * W;                    /* pushed down */
                memcpy(bb + (size_t)y * W + x0, src + x0, sizeof(uint32_t) * (size_t)wd);
            }
            /* a panel on the move is shaded towards its two long edges, so that it reads as a panel even where
               both screens have the same plain background; the shade comes and goes with the movement */
            double sh = 4 * p * (1 - p);
            if (sh > 0.02) {
                enum { E = 10 };
                unsigned kk[E];
                for (int d = 0; d < E; d++) kk[d] = 256 - (unsigned)(100 * sh * (E - d) / E);
                for (int y = 0; y < H; y++) {
                    uint32_t *row = bb + (size_t)y * W + x0;
                    for (int d = 0; d < E; d++) { row[d] = sc_dim(row[d], kk[d]); row[wd - 1 - d] = sc_dim(row[wd - 1 - d], kk[d]); }
                }
            }
        }
        break; }
    case TR_GLITCH: {
        /* A signal fault, short and in the middle: a few broad bands of the picture jump sideways, their edges
           split a little into red and blue, some already show the other screen, and half-way through the picture
           is the new one. Where a band has moved away, the other screen shows through. Calm at both ends. */
        double g = a < 0.5 ? a * 2 : (1 - a) * 2;              /* 0 .. 1 .. 0 */
        g = g * g;
        int tonew = a >= 0.5;
        unsigned seed = sc_hash(0x9e37u + sc_tr_seed * 0x2545f491u + (unsigned)(a * 10));   /* the pattern changes ten times on the way */
        int maxd = (int)(72 * g), split = (int)(3 * g + 0.5);
        static uint32_t line[W];
        memcpy(sc_tmp, bb, all);
        for (int y = 0; y < H;) {
            unsigned h = sc_hash(seed + (unsigned)y * 7919u);
            int bh = 24 + (int)(h % 37); if (y + bh > H) bh = H - y;         /* bands of 24 to 60 rows */
            int moved = (h >> 8) % 100 < (unsigned)(6 + 44 * g);
            int other = (h >> 16) % 100 < (unsigned)(30 * g);            /* this band shows the screen we are not on yet / any more */
            int dx = moved && maxd > 0 ? (int)((h >> 20) % (unsigned)(2 * maxd + 1)) - maxd : 0;
            int sp = dx ? split : 0;
            const uint32_t *from = (tonew != other) ? sc_tmp : sc_prev;
            const uint32_t *back = from == sc_tmp ? sc_prev : sc_tmp;    /* seen where the band has moved away */
            for (int r = 0; r < bh; r++) {
                const uint32_t *src = from + (size_t)(y + r) * W, *bk = back + (size_t)(y + r) * W; uint32_t *row = bb + (size_t)(y + r) * W;
                if (!dx) { if (from != sc_tmp) memcpy(row, src, sizeof(uint32_t) * W); continue; }
                if (dx > 0) { memcpy(line, bk, sizeof(uint32_t) * (size_t)dx); memcpy(line + dx, src, sizeof(uint32_t) * (size_t)(W - dx)); }
                else { memcpy(line, src - dx, sizeof(uint32_t) * (size_t)(W + dx)); memcpy(line + (W + dx), bk + (W + dx), sizeof(uint32_t) * (size_t)(-dx)); }
                if (!sp) { memcpy(row, line, sizeof(uint32_t) * W); continue; }
                for (int x = 0; x < W; x++) {
                    int xr = x + sp < W ? x + sp : W - 1, xb = x - sp >= 0 ? x - sp : 0;
                    row[x] = 0xff000000u | (line[xr] & 0xff0000u) | (line[x] & 0x00ff00u) | (line[xb] & 0xffu);
                }
            }
            y += bh;
        }
        unsigned la = g >= 0.3 ? (unsigned)(210 * g) : 0;                /* only inside the burst: a faint bar reads as a stray divider */
        for (int i = 0; i < 3 && la; i++) {                              /* three short bars of the accent colour in the fault */
            unsigned h = sc_hash(seed ^ (0x51u + (unsigned)i * 131u));
            int ly = (int)(h % (unsigned)(H - 3)), len = 60 + (int)((h >> 10) % 200), lx = (int)((h >> 18) % (unsigned)(W - len));
            for (int r = 0; r < 3; r++) { uint32_t *row = bb + (size_t)(ly + r) * W + lx; for (int x = 0; x < len; x++) row[x] = sc_lerp(row[x], accent, la); }
        }
        break; }
    }
}

static void draw_scene(void) {
    Scene *s = g_scene;
    sc_wait_ms = 500;
    if (sc_cur >= s->nscr) sc_cur = 0;
    if (g_go_want >= 0) {                        /* the PC asked for a screen (double-click in Brick Studio): as a button press */
        if (g_go_want < s->nscr && g_go_want != sc_cur) sc_goto(g_go_want);
        sc_last_input = g_time; g_go_want = -1;
    }
    if (s->nscr > 1 && s->rot > 0 && !sc_manual) {                  /* auto-rotation, paused for a while after a key press */
        int dur = s->scr[sc_cur].dur > 0 ? s->scr[sc_cur].dur : s->rot;
        if (g_time - sc_last_input >= s->resume) {
            double left = dur - (g_time - sc_last_rot);
            if (left <= 0) sc_goto(sc_cur + 1);
            else if (left * 1000 < sc_wait_ms) sc_wait_ms = (int)(left * 1000) + 1;
        } else sc_last_rot = g_time;                  /* the screen gets its full time again after the pause */
    }
    if (sc_tr_t0 >= 0 && !sc_tr_pending && sc_prev && sc_tmp && sc_next) {
        /* A change of screen is under way and both pictures are in hand: the screen we leave (sc_prev) and the
           incoming one as it was drawn when the change began (sc_next). Until the change is over only the two
           are put together - the incoming screen is not drawn again for every frame. Drawing a full screen takes
           the Brick several times longer than a frame may last, and the change would stutter; its numbers and
           an animated backdrop stand still for that half second instead, which nobody sees. */
        /* The frame that began the change had to draw a whole screen and came late. The clock starts here, with
           the first frame that only puts the two pictures together, so the beginning of the movement is not lost. */
        if (sc_tr_arm) { sc_tr_arm = 0; sc_tr_t0 = g_time - 0.012; }
        double a = (g_time - sc_tr_t0) * 1000.0 / (s->trd > 0 ? s->trd : 450);
        if (a >= 0 && a < 1) {
            memcpy(bb, sc_next, sizeof(uint32_t) * W * H);
            sc_transition(sc_tr_kind, a, sc_tr_dir, s->has_accent ? s->accent : th->accent);
            sc_wait_ms = 6;
            return;
        }
        sc_tr_t0 = -1;                           /* over: from here on the screen is drawn live again */
    }
    Theme pal = *th; const Theme *th_keep = th;
    if (s->has_accent) { pal.accent = pal.cpu = pal.ok = s->accent; th = &pal; }
    g_nscr = s->nscr; g_scr = sc_cur;
    rect(0, 0, W, H, s->tbg ? C_BG : s->bg, 255);
    int dash = s->dash;
    int i0 = s->scr[sc_cur].first, i1 = i0 + s->scr[sc_cur].n;
    g_hdr_power = 1;                     /* a POWER block on this screen carries the figure: the header does not repeat it */
    for (int i = i0; i < i1; i++) if (s->L[i].type == LT_WID && s->L[i].kind == WK_SEC && !strcmp(s->L[i].sid, "power")) g_hdr_power = 0;
    for (int i = i0; i <= i1; i++) {
        ScLayer *l = &s->L[i];
        /* the theme dashboard goes above the backdrop layers and below logos and widgets */
        if (dash && (i == i1 || (l->type != LT_WALL && l->type != LT_ANIM))) {
            int backed = i > i0;                          /* no backdrop layer: the theme keeps its own background */
            g_under = backed; g_panel_a = backed ? (unsigned)s->dasha : 255;
            g_nlb = s->nlb; memcpy(g_lbk, s->lbk, sizeof g_lbk); memcpy(g_lbv, s->lbv, sizeof g_lbv);
            g_tsh = s->ts;
            if (s->nscr > 1) cur_page = sc_cur % NPAGE;      /* a classic dashboard has two pages: screen 1 shows the first, screen 2 the second */
            draw_dashboard(g_live);
            g_tsh = 0;
            g_under = 0; g_panel_a = 255; g_nlb = 0; dash = 0;
        }
        if (i == i1) break;
        switch (l->type) {
        case LT_WALL:
            sc_blit(l->px, l->pw, l->ph, l->x, l->y, (unsigned)l->op, 1);
            if (l->scrim) rect(0, 0, W, H, 0x000000, (unsigned)l->scrim);
            break;
        case LT_IMG:
            sc_image(l);
            break;
        case LT_ANIM:
            sc_anim_tick(l->an);
            if (l->an->opaque && l->an->scale > 1) sc_blit_scaled(l->an->buf, l->an->w, l->an->h, l->x, l->y, l->an->scale);
            else sc_blit(l->an->buf, l->an->w, l->an->h, l->x, l->y, (unsigned)l->op, l->an->opaque);
            if (l->scrim) rect(0, 0, W, H, 0x000000, (unsigned)l->scrim);
            break;
        case LT_WID:
            g_tsh = l->tsh; sc_widget(l); g_tsh = 0;
            break;
        }
    }
    g_hdr_power = 1;
    if (s->vig) {                    /* edge darkening: line fills only, static */
        int band = 150, maxa = 70;
        for (int i = 0; i < band; i++) {
            unsigned a = (unsigned)(maxa * (band - i) / band);
            rect(0, i, W, 1, 0x000000, a); rect(0, H - 1 - i, W, 1, 0x000000, a);
            rect(i, 0, 1, H, 0x000000, a); rect(W - 1 - i, 0, 1, H, 0x000000, a);
        }
    }
    if (s->scan) for (int y = 0; y < H; y += 3) rect(0, y, W, 1, 0x000000, 34);
    th = th_keep; g_nscr = 0;
    if (sc_tr_pending && sc_prev && sc_tmp && sc_next) {
        /* a change begins with this frame: keep the incoming screen as just drawn, and show the first step
           (which is still the screen we leave) */
        sc_tr_pending = 0; sc_tr_t0 = g_time; sc_tr_arm = 1;
        memcpy(sc_next, bb, sizeof(uint32_t) * W * H);
        sc_transition(sc_tr_kind, 0, sc_tr_dir, s->has_accent ? s->accent : th->accent);
        sc_wait_ms = 6;
    } else sc_tr_pending = 0;
}

#ifndef PCMON_QA
/* hot reload: Brick Studio replaces scene.txt atomically; a broken document keeps the last good scene */
static void sc_poll(void) {
    static time_t mt; static off_t sz; static int seen;
    struct stat sb;
    if (stat("scene.txt", &sb) != 0) {
        if (seen) { sc_free(g_scene); g_scene = NULL; seen = 0; }
        return;
    }
    if (seen && sb.st_mtime == mt && sb.st_size == sz) return;
    mt = sb.st_mtime; sz = sb.st_size; seen = 1;
    Scene *n = sc_load("scene.txt");
    if (n) { sc_free(g_scene); g_scene = n; }
}
#endif

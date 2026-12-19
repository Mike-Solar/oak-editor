/*
 * Quercus Video Editor - Non-Linear Video Editor
 * Copyright (C) 2026 Quercus Team
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */

/*
 * 最小测试插件（M11 §2.4 的交付物；build.rs 编译为共享库，
 * 运行时装配成 quercus-test-plugin.ofx.bundle 供 host 扫描）。
 *
 * filter 上下文：
 *  - 参数：gain（Double，默认 0）
 *  - clip：Source（输入，RGBA）、Output
 *  - describe/describeInContext 建参数与 clip；
 *  - getClipPreferences：全链路 F32+RGBA、帧率 24；
 *  - render：把输出图像填成常量 0.5（RGBA float），alpha=1；
 *  - getRoD：project size；getRoI：原样返回 region；
 *  - isIdentity：不设 → 非透传；
 *  - begin/endSequenceRender：记日志（状态码 OK）。
 */

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdarg.h>
#ifdef _WIN32
#include <windows.h>
#else
#include <unistd.h>
#endif

/* Windows 上插件 DLL 带自己的 CRT 环境块：宿主 Rust 侧的
 * std::env::set_var 走 SetEnvironmentVariableW，只更新 Win32 进程
 * 环境，插件里 getenv 读的 CRT `_environ` 看不到它。marker 路径
 * 统一经 Win32 进程环境读取（POSIX 下就是 getenv）。 */
static const char *marker_env(const char *name)
{
#ifdef _WIN32
    static char buf[32768];
    DWORD n = GetEnvironmentVariableA(name, buf, (DWORD)sizeof buf);
    if (n == 0 || n >= sizeof buf)
        return NULL;
    return buf;
#else
    return getenv(name);
#endif
}

#include "ofxCore.h"
#include "ofxColour.h"
#include "ofxDrawSuite.h"
#include "ofxGPURender.h"
#include "ofxImageEffect.h"
#include "ofxInteract.h"
#include "ofxKeySyms.h"
#include "ofxMessage.h"
#include "ofxParam.h"
#include "ofxProgress.h"
#include "ofxProperty.h"

#ifdef __APPLE__
#include <OpenGL/gl.h>
#else
#ifdef _WIN32
#define GLCALL __stdcall
#else
#define GLCALL
#endif
extern void GLCALL glClearColor(float,float,float,float);
extern void GLCALL glClear(unsigned int);
extern const unsigned char *GLCALL glGetString(unsigned int);
#define GL_COLOR_BUFFER_BIT 0x4000
#endif

/* kOfxImageEffectGLFormatRGBA 在 vendored ofxOpenGLRender.h 是 stub
 * 未收录（OpenFX 1.4 规范名），按规范定义。kOfxImageEffectPropIsIdentity
 * 同理（vendored ofxImageEffect.h 只文档化了该属性，未给宏）。 */
#define GL_FORMAT_RGBA "OfxImageEffectGLFormatRGBA"
#define kOfxImageEffectPropIsIdentity "OfxImageEffectPropIsIdentity"

static OfxHost *g_host = NULL;
static const OfxPropertySuiteV1 *g_propSuite = NULL;
static const OfxImageEffectSuiteV1 *g_imageEffectSuite = NULL;
static const OfxParameterSuiteV1 *g_paramSuite = NULL;
static const OfxMessageSuiteV1 *g_messageSuite = NULL;
static const OfxProgressSuiteV1 *g_progressSuite = NULL;
static const OfxImageEffectOpenGLRenderSuiteV1 *g_glSuite = NULL;
static const OfxDrawSuiteV1 *g_drawSuite = NULL;
static const OfxInteractSuiteV1 *g_interactSuite = NULL;

/* 宿主扩展（vendored ofxInteract.h 未收录的 action 名与属性名）。 */
#ifndef kOfxInteractActionIdle
#define kOfxInteractActionIdle "OfxInteractActionIdle"
#endif
#ifndef kOfxInteractPropViewportSize
#define kOfxInteractPropViewportSize "QuercusOfxInteractPropViewportSize"
#endif
#ifndef kOfxInteractPropBackgroundImage
#define kOfxInteractPropBackgroundImage "OfxInteractPropBackgroundImage"
#endif

/* push button 的 instanceChanged 调用计数（宿主按下按钮后应路由
 * kOfxActionInstanceChanged/UserEdited 到这里）。 */
static int g_button_instance_changed = 0;

/* ---------- suite 便捷封装 ---------- */

/* 记录一次 push button 的 instanceChanged：计数自增，并在
 * OAK_TEST_PLUGIN_INSTANCECHANGED_MARKER 指向的文件追加一行（宿主
 * 测试断言用；未设环境变量时静默）。 */
static void record_button_instance_changed(void)
{
    g_button_instance_changed++;
    const char *marker = marker_env("OAK_TEST_PLUGIN_INSTANCECHANGED_MARKER");
    if (!marker)
        return;
    FILE *f = fopen(marker, "a");
    if (!f)
        return;
    fprintf(f, "button instanceChanged count=%d\n", g_button_instance_changed);
    fclose(f);
}

static OfxStatus propSetString(OfxPropertySetHandle h, const char *name, int index, const char *v)
{
    return g_propSuite->propSetString(h, name, index, v);
}

static OfxStatus propSetStringN(OfxPropertySetHandle h, const char *name, int count, const char **v)
{
    return g_propSuite->propSetStringN(h, name, count, v);
}

static OfxStatus propSetPointer(OfxPropertySetHandle h, const char *name, int index, void *v)
{
    return g_propSuite->propSetPointer(h, name, index, v);
}

static OfxStatus propSetDoubleN(OfxPropertySetHandle h, const char *name, int count, const double *v)
{
    return g_propSuite->propSetDoubleN(h, name, count, v);
}

static OfxStatus propGetDouble(OfxPropertySetHandle h, const char *name, int index, double *v)
{
    return g_propSuite->propGetDouble(h, name, index, v);
}

static OfxStatus propGetInt(OfxPropertySetHandle h, const char *name, int index, int *v)
{
    return g_propSuite->propGetInt(h, name, index, v);
}

static OfxStatus propGetIntN(OfxPropertySetHandle h, const char *name, int count, int *v)
{
    return g_propSuite->propGetIntN(h, name, count, v);
}

static OfxStatus propGetPointer(OfxPropertySetHandle h, const char *name, int index, void **v)
{
    return g_propSuite->propGetPointer(h, name, index, v);
}

/* 协商期 per-clip 属性名：前缀_clip */
static void setClipPref(OfxPropertySetHandle out, const char *prefix, const char *clip, const char *value)
{
    char name[256];
    snprintf(name, sizeof(name), "%s_%s", prefix, clip);
    propSetString(out, name, 0, value);
}

/* ---------- setHost（mandatory 第一个调用） ---------- */

static void setHost(OfxHost *host)
{
    g_host = host;
    if (!host)
        return;
    g_propSuite = (const OfxPropertySuiteV1 *)host->fetchSuite(host->host, kOfxPropertySuite, 1);
    g_imageEffectSuite =
        (const OfxImageEffectSuiteV1 *)host->fetchSuite(host->host, kOfxImageEffectSuite, 1);
    g_paramSuite = (const OfxParameterSuiteV1 *)host->fetchSuite(host->host, kOfxParameterSuite, 1);
    g_messageSuite = (const OfxMessageSuiteV1 *)host->fetchSuite(host->host, kOfxMessageSuite, 1);
    g_progressSuite = (const OfxProgressSuiteV1 *)host->fetchSuite(host->host, kOfxProgressSuite, 1);
    g_glSuite = (const OfxImageEffectOpenGLRenderSuiteV1 *)host->fetchSuite(
        host->host, kOfxOpenGLRenderSuite, 1);
    g_drawSuite = (const OfxDrawSuiteV1 *)host->fetchSuite(host->host, kOfxDrawSuite, 1);
    g_interactSuite = (const OfxInteractSuiteV1 *)host->fetchSuite(host->host, kOfxInteractSuite, 1);
}

/* ---------- action 实现 ---------- */

static OfxStatus describeFilter(const void *handle, int is_gl, int temporal)
{
    if (temporal)
        g_propSuite->propSetInt(handle, kOfxImageEffectPropTemporalClipAccess, 0, 1);
    const char *comps[] = { kOfxImageComponentRGBA, kOfxImageComponentRGB, kOfxImageComponentAlpha };

    g_propSuite->propSetInt((OfxPropertySetHandle)handle, kOfxImageEffectPropSupportsMultipleClipPARs, 0, 1);
    if (getenv("OAK_TEST_SINGLE"))
        g_propSuite->propSetInt((OfxPropertySetHandle)handle, kOfxImageEffectPluginPropSingleInstance, 0, 1);
    propSetString(handle, kOfxPropLabel, 0, "Quercus Test Plugin");
    propSetStringN(handle, kOfxImageEffectPropSupportedContexts, 1,
                   &(const char *){ kOfxImageEffectContextFilter });

    /* ofxColour（M11 §4）：声明 OCIO 色彩管理能力与可用配置。 */
    propSetString(handle, kOfxImageEffectPropColourManagementStyle, 0,
                  kOfxImageEffectColourManagementOCIO);
    {
        const char *configs[] = { "ofx-native-v1.5_aces-v1.3_ocio-v2.3" };
        propSetStringN(handle, kOfxImageEffectPropColourManagementAvailableConfigs, 1, configs);
    }

    /* GL 能力（M11 §4）：GL 变体声明 "true" + 支持位深（F32）。
     * CPU 变体保持默认 "false"。 */
    if (is_gl) {
        propSetString(handle, kOfxImageEffectPropOpenGLRenderSupported, 0, "true");
        {
            const char *depths[] = { kOfxBitDepthFloat };
            propSetStringN(handle, kOfxOpenGLPropPixelDepth, 1, depths);
        }
    }

    /* 参数族：gain（Double，带 display min/max）、mode（Choice，
     * 两选项）、debug（Double，secret）、label（String）。 */
    OfxPropertySetHandle paramProps = NULL;
    OfxStatus st = g_paramSuite->paramDefine((OfxParamSetHandle)handle, kOfxParamTypeDouble, "gain", &paramProps);
    if (st != kOfxStatOK)
        return st;
    propSetString(paramProps, kOfxPropLabel, 0, "Gain");
    {
        const double min = -2.0, max = 2.0;
        g_propSuite->propSetDouble(paramProps, kOfxParamPropDisplayMin, 0, min);
        g_propSuite->propSetDouble(paramProps, kOfxParamPropDisplayMax, 0, max);
    }

    st = g_paramSuite->paramDefine((OfxParamSetHandle)handle, kOfxParamTypeChoice, "mode", &paramProps);
    if (st != kOfxStatOK)
        return st;
    propSetString(paramProps, kOfxPropLabel, 0, "Mode");
    {
        const char *options[] = { "Fast", "High" };
        g_propSuite->propSetStringN(paramProps, kOfxParamPropChoiceOption, 2, options);
    }

    st = g_paramSuite->paramDefine((OfxParamSetHandle)handle, kOfxParamTypeDouble, "debug", &paramProps);
    if (st != kOfxStatOK)
        return st;
    g_propSuite->propSetInt(paramProps, kOfxParamPropSecret, 0, 1);

    st = g_paramSuite->paramDefine((OfxParamSetHandle)handle, kOfxParamTypeString, "label", &paramProps);
    if (st != kOfxStatOK)
        return st;
    propSetString(paramProps, kOfxPropLabel, 0, "Label");

    /* push button：无值，按下经 instanceChanged (UserEdited) 通知
     * 插件（ofxCore.h kOfxActionInstanceChanged）。 */
    st = g_paramSuite->paramDefine((OfxParamSetHandle)handle, kOfxParamTypePushButton, "button", &paramProps);
    if (st != kOfxStatOK)
        return st;
    propSetString(paramProps, kOfxPropLabel, 0, "Button");

    if (getenv("OAK_TEST_LIFECYCLE")) {
        st = g_paramSuite->paramDefine((OfxParamSetHandle)handle, kOfxParamTypeBytes, "private", &paramProps);
        if (st != kOfxStatOK) return st;
        g_propSuite->propSetInt(paramProps, kOfxParamPropSecret, 0, 1);
    }

    /* clip：Source + Output。 */
    OfxPropertySetHandle clipProps = NULL;
    st = g_imageEffectSuite->clipDefine((OfxImageEffectHandle)handle, "Source", &clipProps);
    if (st != kOfxStatOK)
        return st;
    propSetStringN(clipProps, kOfxImageEffectPropSupportedComponents, 3, comps);
    propSetString(clipProps, kOfxPropLabel, 0, "Source");
    if (temporal)
        g_propSuite->propSetInt(clipProps, kOfxImageEffectPropTemporalClipAccess, 0, 1);

    st = g_imageEffectSuite->clipDefine((OfxImageEffectHandle)handle, "Output", &clipProps);
    if (st != kOfxStatOK)
        return st;
    propSetStringN(clipProps, kOfxImageEffectPropSupportedComponents, 3, comps);
    return kOfxStatOK;
}

static OfxStatus actionDescribe(const void *handle, int is_gl)
{
    return describeFilter(handle, is_gl, 0);
}

static OfxStatus actionGetClipPreferences(OfxPropertySetHandle outArgs)
{
    setClipPref(outArgs, "OfxImageClipPropComponents", "Source", kOfxImageComponentRGBA);
    setClipPref(outArgs, "OfxImageClipPropDepth", "Source", kOfxBitDepthFloat);
    setClipPref(outArgs, "OfxImageClipPropComponents", "Output", kOfxImageComponentRGBA);
    setClipPref(outArgs, "OfxImageClipPropDepth", "Output", kOfxBitDepthFloat);
    g_propSuite->propSetDouble(outArgs, kOfxImageEffectPropFrameRate, 0, 24.0);
    g_propSuite->propSetString(outArgs, kOfxImageClipPropFieldOrder, 0, kOfxImageFieldNone);
    return kOfxStatOK;
}

static OfxStatus actionGetRoD(OfxPropertySetHandle outArgs)
{
    const double rod[4] = { 0.0, 0.0, 1920.0, 1080.0 };
    propSetDoubleN(outArgs, kOfxImageEffectPropRegionOfDefinition, 4, rod);
    return kOfxStatOK;
}

static OfxStatus actionGetRoI(OfxImageEffectHandle inst, OfxPropertySetHandle inArgs,
                              OfxPropertySetHandle outArgs)
{
    /* 对每个输入 clip 回填 region（此处原样返回 Output 的 window 即可）。 */
    OfxImageClipHandle clip = NULL;
    OfxPropertySetHandle clipProps = NULL;
    OfxStatus st = g_imageEffectSuite->clipGetHandle(inst, "Source", &clip, &clipProps);
    if (st != kOfxStatOK)
        return st;
    double region[4] = { 0.0, 0.0, 0.0, 0.0 };
    st = g_propSuite->propGetDoubleN(inArgs, kOfxImageEffectPropRegionOfInterest, 4, region);
    if (st != kOfxStatOK)
        return st;
    char name[256];
    snprintf(name, sizeof(name), "OfxImageEffectPropRegionOfInterest_%s", "Source");
    st = propSetDoubleN(outArgs, name, 4, region);
    fprintf(stderr, "DBG getRoI read=(%g,%g,%g,%g) set st=%d\n", region[0], region[1], region[2], region[3], st);
    if (st != kOfxStatOK)
        return st;
    return kOfxStatOK;
}

static void record_project(const char *phase, OfxImageEffectHandle inst, OfxPropertySetHandle args)
{
    const char *path = getenv("OAK_TEST_PROJECT");
    if (!path) return;
    OfxPropertySetHandle props = NULL;
    if (g_imageEffectSuite->getPropertySet(inst, &props) != kOfxStatOK) return;
    double width = 0, height = 0, fps = 0, par = 0, duration = 0;
    int interactive = -1;
    propGetDouble(props, kOfxImageEffectPropProjectSize, 0, &width);
    propGetDouble(props, kOfxImageEffectPropProjectSize, 1, &height);
    propGetDouble(props, kOfxImageEffectPropFrameRate, 0, &fps);
    propGetDouble(props, kOfxImageEffectPropProjectPixelAspectRatio, 0, &par);
    propGetDouble(props, kOfxImageEffectInstancePropEffectDuration, 0, &duration);
    g_propSuite->propGetInt(props, kOfxPropIsInteractive, 0, &interactive);
    FILE *log = fopen(path, "a");
    if (log) {
        fprintf(log, "%s %.12g %.12g %.12g %.12g %.12g %d\n",
                phase, width, height, fps, par, duration, interactive);
        OfxImageClipHandle clip = NULL;
        OfxPropertySetHandle source = NULL;
        if (g_imageEffectSuite->clipGetHandle(inst, "Source", &clip, &source) == kOfxStatOK) {
            double rate = 0, range[2] = {0, 0};
            propGetDouble(source, kOfxImageEffectPropUnmappedFrameRate, 0, &rate);
            g_propSuite->propGetDoubleN(source, kOfxImageEffectPropUnmappedFrameRange, 2, range);
            double time = -1, mapped[2] = {-1, -1};
            int continuous = -1;
            char *depth = NULL, *components = NULL;
            if (args) propGetDouble(args, kOfxPropTime, 0, &time);
            g_propSuite->propGetDoubleN(source, kOfxImageEffectPropFrameRange, 2, mapped);
            g_propSuite->propGetInt(source, kOfxImageClipPropContinuousSamples, 0, &continuous);
            g_propSuite->propGetString(source, kOfxImageClipPropUnmappedPixelDepth, 0, &depth);
            g_propSuite->propGetString(source, kOfxImageClipPropUnmappedComponents, 0, &components);
            fprintf(log, "source %.12g %.12g %.12g %.12g %.12g %.12g %d %s %s\n",
                    rate, range[0], range[1], time, mapped[0], mapped[1], continuous,
                    depth ? depth : "?", components ? components : "?");
        }
        fclose(log);
    }
}

static OfxStatus actionRender(OfxImageEffectHandle inst, OfxPropertySetHandle inArgs)
{
    double time = 0.0;
    propGetDouble(inArgs, kOfxPropTime, 0, &time);

    OfxImageClipHandle clip = NULL;
    OfxPropertySetHandle clipProps = NULL;
    OfxStatus st = g_imageEffectSuite->clipGetHandle(inst, "Output", &clip, &clipProps);
    if (st != kOfxStatOK)
        return st;

    OfxPropertySetHandle image = NULL;
    st = g_imageEffectSuite->clipGetImage(clip, time, NULL, &image);
    if (st != kOfxStatOK)
        return st;

    void *data = NULL;
    int rowBytes = 0;
    int bounds[4] = { 0, 0, 0, 0 };
    propGetPointer(image, kOfxImagePropData, 0, &data);
    propGetInt(image, kOfxImagePropRowBytes, 0, &rowBytes);
    propGetIntN(image, kOfxImagePropBounds, 4, bounds);

    /* 进度：Start → Update(0.5)（取消则中止）→ End。 */
    if (g_progressSuite) {
        g_progressSuite->progressStart((OfxImageEffectHandle)inst, "render");
        OfxStatus ps = g_progressSuite->progressUpdate((OfxImageEffectHandle)inst, 0.5);
        if (ps != kOfxStatOK) {
            g_progressSuite->progressEnd((OfxImageEffectHandle)inst);
            return kOfxStatFailed;
        }
    }

    int w = bounds[2] - bounds[0];
    int h = bounds[3] - bounds[1];
    if (data && w > 0 && h > 0) {
        /* 常量 0.5（RGBA float）；alpha=1。 */
        for (int y = 0; y < h; y++) {
            float *row = (float *)((char *)data + (size_t)y * (size_t)rowBytes);
            for (int x = 0; x < w; x++) {
                row[x * 4 + 0] = 0.5f;
                row[x * 4 + 1] = 0.5f;
                row[x * 4 + 2] = 0.5f;
                row[x * 4 + 3] = 1.0f;
            }
        }
    }

    g_imageEffectSuite->clipReleaseImage(image);
    if (g_progressSuite) {
        g_progressSuite->progressEnd((OfxImageEffectHandle)inst);
    }
    return kOfxStatOK;
}

/* ---------- 慢速变体（M3）：取消 e2e 测试 ---------- */

/* progressUpdate 之间的睡眠（宿主取消在渲染中置位，下一次
 * progressUpdate 返回非 OK，插件立即中止）。 */
static void slow_sleep_ms(int ms)
{
#ifdef _WIN32
    Sleep((DWORD)ms);
#else
    usleep((useconds_t)ms * 1000);
#endif
}

/* 100 次 progressUpdate x 20ms（约 2 秒）：把输出填成常量 0.25。
 * 任一次 progressUpdate 返回非 OK（宿主取消）→ kOfxStatFailed。 */
static OfxStatus actionRenderSlow(OfxImageEffectHandle inst, OfxPropertySetHandle inArgs)
{
    double time = 0.0;
    propGetDouble(inArgs, kOfxPropTime, 0, &time);

    OfxImageClipHandle clip = NULL;
    OfxPropertySetHandle clipProps = NULL;
    OfxStatus st = g_imageEffectSuite->clipGetHandle(inst, "Output", &clip, &clipProps);
    if (st != kOfxStatOK)
        return st;

    OfxPropertySetHandle image = NULL;
    st = g_imageEffectSuite->clipGetImage(clip, time, NULL, &image);
    if (st != kOfxStatOK)
        return st;

    void *data = NULL;
    int rowBytes = 0;
    int bounds[4] = { 0, 0, 0, 0 };
    propGetPointer(image, kOfxImagePropData, 0, &data);
    propGetInt(image, kOfxImagePropRowBytes, 0, &rowBytes);
    propGetIntN(image, kOfxImagePropBounds, 4, bounds);

    if (g_progressSuite) {
        g_progressSuite->progressStart((OfxImageEffectHandle)inst, "slow-render");
        for (int i = 0; i < 100; i++) {
            OfxStatus ps = g_progressSuite->progressUpdate((OfxImageEffectHandle)inst,
                                                           (double)(i + 1) / 100.0);
            if (ps != kOfxStatOK) {
                g_progressSuite->progressEnd((OfxImageEffectHandle)inst);
                return kOfxStatFailed;
            }
            slow_sleep_ms(20);
        }
    }

    int w = bounds[2] - bounds[0];
    int h = bounds[3] - bounds[1];
    if (data && w > 0 && h > 0) {
        for (int y = 0; y < h; y++) {
            float *row = (float *)((char *)data + (size_t)y * (size_t)rowBytes);
            for (int x = 0; x < w; x++) {
                row[x * 4 + 0] = 0.25f;
                row[x * 4 + 1] = 0.25f;
                row[x * 4 + 2] = 0.25f;
                row[x * 4 + 3] = 1.0f;
            }
        }
    }

    g_imageEffectSuite->clipReleaseImage(image);
    if (g_progressSuite) {
        g_progressSuite->progressEnd((OfxImageEffectHandle)inst);
    }
    return kOfxStatOK;
}

/* 慢速变体的效果入口：render 走慢速路径，其余 action 委托基础实现。 */
static OfxStatus mainEntry(const char *action, const void *handle,
                           OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs);

static OfxStatus mainEntrySlow(const char *action, const void *handle,
                               OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs)
{
    if (strcmp(action, kOfxImageEffectActionRender) == 0) {
        return actionRenderSlow((OfxImageEffectHandle)handle, inArgs);
    }
    return mainEntry(action, handle, inArgs, outArgs);
}
/* ---------- ofxColour（M11 §4）：GetOutputColourspace ---------- */

static OfxStatus actionGetOutputColourspace(OfxPropertySetHandle inArgs,
                                            OfxPropertySetHandle outArgs)
{
    /* 优先采纳宿主偏好的第一个色彩空间；否则交叉引用 Source clip
     * （ofxColour.h：cross-reference 是合法回写，宿主须解析）。 */
    int n = 0;
    g_propSuite->propGetDimension(inArgs, kOfxImageClipPropPreferredColourspaces, &n);
    if (n > 0) {
        char *pref = NULL;
        OfxStatus st = g_propSuite->propGetString(
            inArgs, kOfxImageClipPropPreferredColourspaces, 0, &pref);
        if (st == kOfxStatOK && pref) {
            propSetString(outArgs, kOfxImageClipPropColourspace, 0, pref);
            return kOfxStatOK;
        }
    }
    propSetString(outArgs, kOfxImageClipPropColourspace, 0, "OfxColourspace_Source");
    return kOfxStatOK;
}

/* ---------- isIdentity 变体：透传 Source ---------- */

static OfxStatus actionIsIdentity(OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs)
{
    /* 恒透传 Source（时间不变）——宿主应短路 render 直接拷贝 Source
     * 的帧。 */
    propSetString(outArgs, kOfxImageEffectPropIsIdentity, 0, "Source");
    return kOfxStatOK;
}

/* ---------- GL 变体（M11 §4）：attach/detach 与 GL render ---------- */

static OfxStatus actionGLAttached(OfxImageEffectHandle handle)
{
    if (g_messageSuite) {
        g_messageSuite->message(handle, kOfxMessageMessage, "gl-test", "gl-attached");
    }
    return kOfxStatOK;
}

static OfxStatus actionGLDetached(OfxImageEffectHandle handle)
{
    if (g_messageSuite) {
        g_messageSuite->message(handle, kOfxMessageMessage, "gl-test", "gl-detached");
    }
    return kOfxStatOK;
}

/* GL render：经 OpenGL suite 取 Source 与 Output 纹理并上报索引
 * （宿主侧测试经 message 捕获断言）。GL 未使能时回退 CPU render。 */
static void interact_record(const char *fmt, ...);
static int draw_gl_test_pattern(void) {
    const unsigned char *renderer=glGetString(0x1f01);
    const unsigned char *version=glGetString(0x1f02);
    if (!renderer || !*renderer || !version || !*version) return 0;
    fprintf(stderr,"OFX GL_RENDERER=%s GL_VERSION=%s\n",renderer,version);
    interact_record("GL_RENDERER=%s GL_VERSION=%s\n",renderer,version);
    glClearColor(0.1f,0.2f,0.3f,1.0f);
    glClear(GL_COLOR_BUFFER_BIT);
    return 1;
}

static OfxStatus actionRenderGL(OfxImageEffectHandle inst, OfxPropertySetHandle inArgs)
{
    int gl_enabled = 0;
    g_propSuite->propGetInt(inArgs, kOfxImageEffectPropOpenGLEnabled, 0, &gl_enabled);
    if (!gl_enabled) {
        return actionRender(inst, inArgs);
    }
    if (!g_glSuite) {
        return kOfxStatErrMissingHostFeature;
    }

    double time = 0.0;
    propGetDouble(inArgs, kOfxPropTime, 0, &time);

    /* 输入 clip：clipLoadTexture（请求 RGBA）。 */
    OfxImageClipHandle clip = NULL;
    OfxPropertySetHandle clipProps = NULL;
    OfxStatus st = g_imageEffectSuite->clipGetHandle(inst, "Source", &clip, &clipProps);
    if (st != kOfxStatOK)
        return st;
    OfxPropertySetHandle tex = NULL;
    st = g_glSuite->clipLoadTexture(clip, time, kOfxBitDepthFloat, NULL, &tex);
    if (st != kOfxStatOK)
        return st;
    int src_index = 0;
    g_propSuite->propGetInt(tex, kOfxImageEffectPropOpenGLTextureIndex, 0, &src_index);
    if (g_messageSuite) {
        g_messageSuite->message(inst, kOfxMessageMessage, "gl-test", "gl-source-index=%d", src_index);
    }
    st = g_glSuite->clipFreeTexture(tex);
    if (st != kOfxStatOK)
        return st;

    /* 输出 clip：clipLoadTexture(Output)（format 忽略）。 */
    st = g_imageEffectSuite->clipGetHandle(inst, "Output", &clip, &clipProps);
    if (st != kOfxStatOK)
        return st;
    tex = NULL;
    st = g_glSuite->clipLoadTexture(clip, time, NULL, NULL, &tex);
    if (st != kOfxStatOK)
        return st;
    int out_index = 0;
    g_propSuite->propGetInt(tex, kOfxImageEffectPropOpenGLTextureIndex, 0, &out_index);
    if (g_messageSuite) {
        g_messageSuite->message(inst, kOfxMessageMessage, "gl-test", "gl-output-index=%d", out_index);
    }
    st = g_glSuite->clipFreeTexture(tex);
    if (st != kOfxStatOK)
        return st;

    /* 真实绘制：把宿主已绑定的输出 FBO 清成已知颜色
     * (0.1, 0.2, 0.3, 1.0)——宿主 glReadPixels 回读后应得到该颜色，
     * 这是"插件真实走 GL 路径且输出正确"的端到端证据。 */
    if (!draw_gl_test_pattern()) return kOfxStatFailed;

    return kOfxStatOK;
}

static OfxStatus mainEntry(const char *action, const void *handle, OfxPropertySetHandle inArgs,
                           OfxPropertySetHandle outArgs)
{
    const char *marker = getenv("OAK_TEST_LIFECYCLE");
    if (marker) {
        FILE *log = fopen(marker, "a");
        if (log) { fprintf(log, "%s\n", action); fclose(log); }
        if (!strcmp(action, kOfxImageEffectActionRender)) slow_sleep_ms(250);
        if (!strcmp(action, kOfxActionInstanceChanged)) {
            const OfxMessageSuiteV2 *messages = (const OfxMessageSuiteV2 *)g_host->fetchSuite(g_host->host, kOfxMessageSuite, 2);
            if (messages) messages->setPersistentMessage((void *)handle, kOfxMessageWarning, "fixture", "%s", "Fixture warning");
        }
        if (!strcmp(action, kOfxActionSyncPrivateData)) {
            const char *refuse = getenv("OAK_TEST_REFUSE");
            FILE *flag = refuse ? fopen(refuse, "r") : NULL;
            if (flag) { fclose(flag); return kOfxStatFailed; }
            OfxParamSetHandle params = NULL;
            OfxParamHandle param = NULL;
            if (g_imageEffectSuite->getParamSet((OfxImageEffectHandle)handle, &params) != kOfxStatOK ||
                g_paramSuite->paramGetHandle(params, "private", &param, NULL) != kOfxStatOK)
                return kOfxStatFailed;
            static const unsigned char data[] = { 0, 42, 0, 255, 0 };
            OfxBytes value = {data, sizeof(data)}, old = {NULL, 0};
            if (g_paramSuite->paramGetValue(param, &old) == kOfxStatOK &&
                old.length == sizeof(data) && old.data && !memcmp(old.data, data, sizeof(data))) {
                log = fopen(marker, "a");
                if (log) { fprintf(log, "restored-bytes\n"); fclose(log); }
            }
            return g_paramSuite->paramSetValue(param, &value);
        }
    }

    if (strcmp(action, kOfxActionDescribe) == 0 ||
        strcmp(action, kOfxImageEffectActionDescribeInContext) == 0) {
        return actionDescribe(handle, 0);
    }
    if (strcmp(action, kOfxActionCreateInstance) == 0) {
        record_project("create", (OfxImageEffectHandle)handle, NULL);
        /* 经 message suite 发一条（facade 处理器断言用）。 */
        if (g_messageSuite) {
            g_messageSuite->message(handle, kOfxMessageMessage, "test-plugin",
                                    "created id=%d", 7);
        }
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxActionDestroyInstance) == 0 ||
        strcmp(action, kOfxActionLoad) == 0 ||
        strcmp(action, kOfxActionUnload) == 0 ||
        strcmp(action, kOfxImageEffectActionBeginSequenceRender) == 0 ||
        strcmp(action, kOfxImageEffectActionEndSequenceRender) == 0 ||
        strcmp(action, kOfxImageEffectActionIsIdentity) == 0) {
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxImageEffectActionGetClipPreferences) == 0) {
        return actionGetClipPreferences(outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionGetRegionOfDefinition) == 0) {
        return actionGetRoD(outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionGetRegionsOfInterest) == 0) {
        return actionGetRoI((OfxImageEffectHandle)handle, inArgs, outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionGetOutputColourspace) == 0) {
        return actionGetOutputColourspace(inArgs, outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionRender) == 0) {
        record_project("render", (OfxImageEffectHandle)handle, inArgs);
        return actionRender((OfxImageEffectHandle)handle, inArgs);
    }
    if (strcmp(action, kOfxActionInstanceChanged) == 0) {
        /* 宿主按下 push button：kOfxPropName == "button"、
         * kOfxPropChangeReason == kOfxChangeUserEdited。只对 button
         * 计数（其余参数变更静默）。 */
        char *name = NULL;
        g_propSuite->propGetString(inArgs, kOfxPropName, 0, &name);
        if (name && strcmp(name, "button") == 0) {
            record_button_instance_changed();
        }
        return kOfxStatOK;
    }
    return kOfxStatReplyDefault;
}

/* GL 变体入口：describe 带 GL 声明；render 走 GL suite；attach/
 * detach 上报。 */
static OfxStatus mainEntryGL(const char *action, const void *handle,
                             OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs)
{
    if (strcmp(action, kOfxActionDescribe) == 0 ||
        strcmp(action, kOfxImageEffectActionDescribeInContext) == 0) {
        return actionDescribe(handle, 1);
    }
    if (strcmp(action, kOfxActionCreateInstance) == 0) {
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxActionDestroyInstance) == 0 ||
        strcmp(action, kOfxActionLoad) == 0 ||
        strcmp(action, kOfxActionUnload) == 0 ||
        strcmp(action, kOfxImageEffectActionBeginSequenceRender) == 0 ||
        strcmp(action, kOfxImageEffectActionEndSequenceRender) == 0 ||
        strcmp(action, kOfxImageEffectActionIsIdentity) == 0) {
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxActionOpenGLContextAttached) == 0) {
        return actionGLAttached((OfxImageEffectHandle)handle);
    }
    if (strcmp(action, kOfxActionOpenGLContextDetached) == 0) {
        return actionGLDetached((OfxImageEffectHandle)handle);
    }
    if (strcmp(action, kOfxImageEffectActionGetClipPreferences) == 0) {
        return actionGetClipPreferences(outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionGetRegionOfDefinition) == 0) {
        return actionGetRoD(outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionGetRegionsOfInterest) == 0) {
        return actionGetRoI((OfxImageEffectHandle)handle, inArgs, outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionGetOutputColourspace) == 0) {
        return actionGetOutputColourspace(inArgs, outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionRender) == 0) {
        return actionRenderGL((OfxImageEffectHandle)handle, inArgs);
    }
    return kOfxStatReplyDefault;
}

/* 恒透传变体入口：isIdentity 返回 Source；其余同 CPU 插件。 */
static OfxStatus mainEntryID(const char *action, const void *handle,
                             OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs)
{
    if (strcmp(action, kOfxActionDescribe) == 0 ||
        strcmp(action, kOfxImageEffectActionDescribeInContext) == 0) {
        return actionDescribe(handle, 0);
    }
    if (strcmp(action, kOfxImageEffectActionIsIdentity) == 0) {
        return actionIsIdentity(inArgs, outArgs);
    }
    if (strcmp(action, kOfxImageEffectActionGetOutputColourspace) == 0) {
        return actionGetOutputColourspace(inArgs, outArgs);
    }
    return mainEntry(action, handle, inArgs, outArgs);
}

/* ---------- interact 变体（M11 §5）：自定义 UI 宿主验证 ---------- */

/* interact 调用记录：追加到 OAK_TEST_PLUGIN_INTERACT_MARKER 指向的文件
 * （宿主测试断言用；未设环境变量时静默）。 */
static void interact_record(const char *fmt, ...)
{
    const char *marker = marker_env("OAK_TEST_PLUGIN_INTERACT_MARKER");
    if (!marker)
        return;
    /* Keep LF delimiters byte-exact on Windows too. */
    FILE *f = fopen(marker, "ab");
    if (!f)
        return;
    va_list ap;
    va_start(ap, fmt);
    vfprintf(f, fmt, ap);
    va_end(ap);
    fclose(f);
}

/* 记录 pen 事件的真实参数（inArgs 的 canonical/视口/压力属性）。 */
static void record_pen(const char *action, OfxPropertySetHandle inArgs)
{
    int vp[2] = { 0, 0 };
    double canon[2] = { 0.0, 0.0 };
    double pressure = 0.0;
    g_propSuite->propGetIntN(inArgs, kOfxInteractPropPenViewportPosition, 2, vp);
    g_propSuite->propGetDoubleN(inArgs, kOfxInteractPropPenPosition, 2, canon);
    g_propSuite->propGetDouble(inArgs, kOfxInteractPropPenPressure, 0, &pressure);
    interact_record("%s vp=%d,%d canon=%g,%g pressure=%g\n", action, vp[0], vp[1], canon[0],
                    canon[1], pressure);
}

/* 记录 key 事件的真实参数（keySym/keyString）。 */
static void record_key(const char *action, OfxPropertySetHandle inArgs)
{
    int sym = 0;
    char *s = NULL;
    g_propSuite->propGetInt(inArgs, kOfxPropKeySym, 0, &sym);
    g_propSuite->propGetString(inArgs, kOfxPropKeyString, 0, &s);
    interact_record("%s sym=%d str=%s\n", action, sym, s ? s : "");
}

/* kOfxInteractActionDraw：读 inArgs（viewport/pixelScale/time/
 * backgroundImage/drawContext），经 Draw suite setColour + 原生 GL 画
 * 已知色块（矩形 10..30 canonical）。macOS 上真实绘制；非 macOS 跳过
 * GL。返回 OK。 */
static OfxStatus actionInteractDraw(OfxPropertySetHandle inArgs)
{
    double vp[2] = { 0.0, 0.0 };
    double scale[2] = { 1.0, 1.0 };
    double t = 0.0;
    void *bg = NULL;
    void *drawCtx = NULL;
    g_propSuite->propGetDoubleN(inArgs, kOfxInteractPropViewportSize, 2, vp);
    g_propSuite->propGetDoubleN(inArgs, kOfxInteractPropPixelScale, 2, scale);
    g_propSuite->propGetDouble(inArgs, kOfxPropTime, 0, &t);
    g_propSuite->propGetPointer(inArgs, kOfxInteractPropBackgroundImage, 0, &bg);
    g_propSuite->propGetPointer(inArgs, kOfxInteractPropDrawContext, 0, &drawCtx);

    /* Draw suite 状态真实读写：setColour 写、getColour 读（宿主色板）。 */
    double setcol[4] = { 0.0, 0.0, 0.0, 0.0 };
    double getcol[4] = { 0.0, 0.0, 0.0, 0.0 };
    int setcol_st = kOfxStatFailed, getcol_st = kOfxStatFailed;
    if (g_drawSuite && drawCtx) {
        OfxRGBAColourF col = { 0.9f, 0.1f, 0.2f, 1.0f };
        setcol_st = g_drawSuite->setColour(drawCtx, &col);
        setcol[0] = col.r;
        setcol[1] = col.g;
        setcol[2] = col.b;
        setcol[3] = col.a;
        OfxRGBAColourF bgc = { 0.0f, 0.0f, 0.0f, 0.0f };
        getcol_st = g_drawSuite->getColour(drawCtx, kOfxStandardColourOverlayBackground, &bgc);
        getcol[0] = bgc.r;
        getcol[1] = bgc.g;
        getcol[2] = bgc.b;
        getcol[3] = bgc.a;
    }

    int draw_st = kOfxStatFailed;
#ifdef __APPLE__
    /* 清成暗背景 + Draw suite 画实心矩形（canonical 坐标；宿主经正交
     * 投影映射到视口）。 */
    glClearColor(0.05f, 0.05f, 0.05f, 1.0f);
    glClear(GL_COLOR_BUFFER_BIT);
    if (g_drawSuite && drawCtx) {
        OfxPointD pts[2] = { { 10.0, 10.0 }, { 30.0, 30.0 } };
        draw_st = g_drawSuite->draw(drawCtx, kOfxDrawPrimitiveRectangle, pts, 2);
    }
#else
    (void)0;
#endif

    if (g_drawSuite && drawCtx && t == 0.0 && vp[0] >= 96) {
        double rs[2] = {0};
        g_propSuite->propGetDoubleN(inArgs, kOfxImageEffectPropRenderScale, 2, rs);
        interact_record("preview %gx%g\n", rs[0], rs[1]);
        OfxPointD pos = { 32., 20. };
        interact_record("label %d\n", g_drawSuite->drawText(drawCtx, "Oak", &pos, 0));
    }
    interact_record("draw vp=%gx%g scale=%gx%g t=%g bg=%p setcol_st=%d setcol=%g,%g,%g,%g "
                    "getcol_st=%d getcol=%g,%g,%g,%g draw_st=%d\n",
                    vp[0], vp[1], scale[0], scale[1], t, bg, setcol_st, setcol[0], setcol[1],
                    setcol[2], setcol[3], getcol_st, getcol[0], getcol[1], getcol[2], getcol[3],
                    draw_st);
    return kOfxStatOK;
}

/* interact 入口（经 kOfxImageEffectPluginPropOverlayInteractV2 声明）：
 * 只处理 interact 的 action；效果侧 action 一律 ReplyDefault（不会被
 * 宿主以效果 handle 调到这里）。 */
static OfxStatus mainEntryInteract(const char *action, const void *handle,
                                   OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs)
{
    (void)handle;
    (void)outArgs;
    if (strcmp(action, kOfxActionDescribe) == 0) {
        interact_record("describe\n");
        const char *reject = getenv("OAK_TEST_OVERLAY_REJECT");
        if (reject) {
            FILE *file = fopen(reject, "rb");
            if (file) { fclose(file); return kOfxStatFailed; }
        }
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxActionCreateInstance) == 0) {
        interact_record("create\n");
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxActionDestroyInstance) == 0) {
        interact_record("destroy\n");
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionDraw) == 0) {
        return actionInteractDraw(inArgs);
    }
    if (strcmp(action, kOfxInteractActionPenMotion) == 0) {
        record_pen("pen_motion", inArgs);
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionPenDown) == 0) {
        record_pen("pen_down", inArgs);
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionPenUp) == 0) {
        record_pen("pen_up", inArgs);
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionKeyDown) == 0) {
        int sym = 0;
        g_propSuite->propGetInt(inArgs, kOfxPropKeySym, 0, &sym);
        record_key("key_down", inArgs);
        if (sym >= '1' && sym <= '5') {
            typedef struct {
                OfxStatus (*getTime)(void *, double *);
                OfxStatus (*gotoTime)(void *, double);
                OfxStatus (*getTimeBounds)(void *, double *, double *);
            } Timeline;
            const Timeline *tl = (const Timeline *)g_host->fetchSuite(g_host->host, "OfxTimeLineSuite", 1);
            void *effect = NULL;
            double lo = 0, hi = 0;
            if (!tl || propGetPointer(inArgs, kOfxPropEffectInstance, 0, &effect) != kOfxStatOK ||
                tl->getTimeBounds(effect, &lo, &hi) != kOfxStatOK) return kOfxStatFailed;
            const double targets[] = { lo, 5, hi, -100, hi + 100 };
            return tl->gotoTime(effect, targets[sym - '1']);
        }
        /* Escape → ReplyDefault（宿主应透传该状态：插件未处理，事件
         * 可交视图中的其他对象）。 */
        if (sym == kOfxKey_Escape)
            return kOfxStatReplyDefault;
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionKeyRepeat) == 0) {
        record_key("key_repeat", inArgs);
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionLoseFocus) == 0) {
        interact_record("blur\n");
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionKeyUp) == 0) {
        record_key("key_up", inArgs);
        return kOfxStatOK;
    }
    if (strcmp(action, kOfxInteractActionIdle) == 0) {
        interact_record("idle\n");
        return kOfxStatOK;
    }
    /* GainFocus/LoseFocus 等：默认（ReplyDefault = 未处理，宿主可继续）。 */
    return kOfxStatReplyDefault;
}

static OfxStatus gainControl(const char *action, const void *handle,
                             OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs)
{
    if (!strcmp(action, kOfxInteractActionIdle)) {
        double t = 0.;
        return propGetDouble(inArgs, kOfxPropTime, 0, &t) == kOfxStatOK && t > 0.
            ? kOfxStatOK : kOfxStatFailed;
    }
    if (!strcmp(action, kOfxInteractActionPenDown) || !strcmp(action, kOfxInteractActionPenMotion)) {
        void *effect = NULL;
        OfxParamHandle param = NULL;
        double x = 0., pressure = 0.;
        g_propSuite->propGetDouble(inArgs, kOfxInteractPropPenPressure, 0, &pressure);
        if (pressure <= 0.)
            return kOfxStatReplyDefault;
        if (propGetPointer(inArgs, kOfxPropEffectInstance, 0, &effect) ||
            g_paramSuite->paramGetHandle((OfxParamSetHandle)effect, "gain", &param, NULL) ||
            g_propSuite->propGetDouble(inArgs, kOfxInteractPropPenPosition, 0, &x))
            return kOfxStatFailed;
        g_interactSuite->interactRedraw((OfxInteractHandle)handle);
        return g_paramSuite->paramSetValue(param, x / 100.);
    }
    return mainEntryInteract(action, handle, inArgs, outArgs);
}

/* interact 变体的效果侧 main entry：describe 建参数/clip 并声明 overlay
 * interact V2 入口（指向 mainEntryInteract）；其余效果 action 委托 base
 * mainEntry。 */
static OfxStatus mainEntryInteractEffect(const char *action, const void *handle,
                                         OfxPropertySetHandle inArgs, OfxPropertySetHandle outArgs)
{
    if (strcmp(action, kOfxActionDescribe) == 0 ||
        strcmp(action, kOfxImageEffectActionDescribeInContext) == 0) {
        OfxStatus st = actionDescribe(handle, 0);
        if (st != kOfxStatOK)
            return st;
        OfxParamHandle gain = NULL;
        OfxPropertySetHandle props = NULL;
        if (g_paramSuite->paramGetHandle((OfxParamSetHandle)handle, "gain", &gain, &props))
            return kOfxStatFailed;
        propSetPointer(props, kOfxParamPropInteractV1, 0, (void *)gainControl);
        g_propSuite->propSetDouble(props, kOfxParamPropInteractSizeAspect, 0, 2.);
        g_propSuite->propSetInt(props, kOfxParamPropInteractPreferedSize, 0, 120);
        g_propSuite->propSetInt(props, kOfxParamPropInteractPreferedSize, 1, 60);
        if (g_paramSuite->paramDefine((OfxParamSetHandle)handle, kOfxParamTypeCustom, "shape", &props))
            return kOfxStatFailed;
        propSetString(props, kOfxParamPropDefault, 0, "square");
        propSetPointer(props, kOfxParamPropInteractV1, 0, (void *)mainEntryInteract);
        g_propSuite->propSetInt(props, kOfxParamPropInteractPreferedSize, 0, 120);
        g_propSuite->propSetInt(props, kOfxParamPropInteractPreferedSize, 1, 60);
        return propSetPointer(handle, kOfxImageEffectPluginPropOverlayInteractV2, 0,
                              (void *)mainEntryInteract);
    }
    return mainEntry(action, handle, inArgs, outArgs);
}

/* ---------- 导出 ---------- */

static const OfxPlugin test_plugin = {
    /* pluginApi */ kOfxImageEffectPluginApi,
    /* apiVersion */ kOfxImageEffectPluginApiVersion,
    /* pluginIdentifier */ "org.oak.test-plugin",
    /* pluginVersionMajor */ 1,
    /* pluginVersionMinor */ 0,
    /* setHost */ setHost,
    /* mainEntry */ mainEntry,
};

static const OfxPlugin test_plugin_gl = {
    /* pluginApi */ kOfxImageEffectPluginApi,
    /* apiVersion */ kOfxImageEffectPluginApiVersion,
    /* pluginIdentifier */ "org.oak.test-plugin.gl",
    /* pluginVersionMajor */ 1,
    /* pluginVersionMinor */ 0,
    /* setHost */ setHost,
    /* mainEntry */ mainEntryGL,
};

static const OfxPlugin test_plugin_id = {
    /* pluginApi */ kOfxImageEffectPluginApi,
    /* apiVersion */ kOfxImageEffectPluginApiVersion,
    /* pluginIdentifier */ "org.oak.test-plugin.identity",
    /* pluginVersionMajor */ 1,
    /* pluginVersionMinor */ 0,
    /* setHost */ setHost,
    /* mainEntry */ mainEntryID,
};

static const OfxPlugin test_plugin_interact = {
    /* pluginApi */ kOfxImageEffectPluginApi,
    /* apiVersion */ kOfxImageEffectPluginApiVersion,
    /* pluginIdentifier */ "org.oak.test-plugin.interact",
    /* pluginVersionMajor */ 1,
    /* pluginVersionMinor */ 0,
    /* setHost */ setHost,
    /* mainEntry */ mainEntryInteractEffect,
};

/* M3 取消 e2e：慢速 filter（progressUpdate x20ms 循环，取消即中止）。 */
static const OfxPlugin test_plugin_slow = {
    /* pluginApi */ kOfxImageEffectPluginApi,
    /* apiVersion */ kOfxImageEffectPluginApiVersion,
    /* pluginIdentifier */ "org.oak.test-plugin.slow",
    /* pluginVersionMajor */ 1,
    /* pluginVersionMinor */ 0,
    /* setHost */ setHost,
    /* mainEntry */ mainEntrySlow,
};

/* Time code source and a three-tap temporal filter. Read a different source
 * image for each channel so accidental current-frame substitution is visible. */
static OfxStatus codedRender(OfxImageEffectHandle inst, OfxPropertySetHandle args, int temporal)
{
    double t = 0.;
    if (propGetDouble(args, kOfxPropTime, 0, &t))
        return kOfxStatFailed;
    float rgb[3] = {0};
    if (temporal == 4) {
        OfxImageClipHandle matte = NULL;
        OfxPropertySetHandle props = NULL, image = NULL;
        int connected = 0;
        if (g_imageEffectSuite->clipGetHandle(inst, "MatteA", &matte, &props) ||
            propGetInt(props, "OfxImageClipPropConnected", 0, &connected)) return kOfxStatFailed;
        if (connected) {
            if (t > 6.99 && t < 7.01) {
                interact_record("mask active\n");
                slow_sleep_ms(150);
            }
            double par = 0.;
            if (propGetDouble(props, kOfxImagePropPixelAspectRatio, 0, &par) || par != 1.25)
                return kOfxStatFailed;
            if (g_imageEffectSuite->clipGetImage(matte, t, NULL, &image)) return kOfxStatFailed;
            int rect[4] = {0}, stride = 0;
            void *data = NULL;
            char *components = NULL;
            propGetPointer(image, kOfxImagePropData, 0, &data);
            propGetIntN(image, kOfxImagePropBounds, 4, rect);
            propGetInt(image, kOfxImagePropRowBytes, 0, &stride);
            g_propSuite->propGetString(image, kOfxImageEffectPropComponents, 0, &components);
            if (data && components && !strcmp(components, kOfxImageComponentAlpha) && rect[2]>rect[0] && rect[3]>rect[1]) {
                const float *row = (const float *)((const char *)data + ((rect[3]-rect[1])/2)*stride);
                rgb[0] = row[(rect[2]-rect[0])/2];
                rgb[1] = row[0];
                rgb[2] = 1.f;
            }
            g_imageEffectSuite->clipReleaseImage(image);
            if (!rgb[2]) return kOfxStatFailed;
        }
    } else if (temporal == 1 || temporal == 3) {
        double target = t;
        if (temporal == 3) {
            OfxParamHandle param = NULL;
            if (g_paramSuite->paramGetHandle((OfxParamSetHandle)inst, "SourceTime", &param, NULL) ||
                g_paramSuite->paramGetValueAtTime(param, t, &target) || !(target >= 0. && target < 10000.))
                return kOfxStatFailed;
        }
        OfxImageClipHandle source = NULL;
        OfxPropertySetHandle props = NULL;
        if (g_imageEffectSuite->clipGetHandle(inst, "Source", &source, &props))
            return kOfxStatFailed;
        for (int i = 0; i < 3; ++i) {
            OfxPropertySetHandle sample = NULL;
            double at = t + i - 1.;
            if (temporal == 3) {
                if (i == 1) continue;
                at = (int)target + (i == 2 && target > (int)target);
            }
            if (g_imageEffectSuite->clipGetImage(source, at, NULL, &sample))
                return kOfxStatFailed;
            void *data = NULL;
            propGetPointer(sample, kOfxImagePropData, 0, &data);
            int rect[4] = {0}, step = 0;
            propGetIntN(sample, kOfxImagePropBounds, 4, rect);
            propGetInt(sample, kOfxImagePropRowBytes, 0, &step);
            if (data && rect[2] > rect[0] && rect[3] > rect[1]) {
                double sum = 0.;
                for (int y = 0; y < rect[3]-rect[1]; ++y) {
                    const float *row = (const float *)((const char *)data + y * step);
                    for (int x = 0; x < rect[2]-rect[0]; ++x)
                        sum += row[4*x];
                }
                rgb[i] = (float)(sum / ((rect[2]-rect[0]) * (rect[3]-rect[1])));
            }
            g_imageEffectSuite->clipReleaseImage(sample);
            if (!data)
                return kOfxStatFailed;
        }
        if (temporal == 3)
            rgb[1] = (float)(rgb[0] + (target - (int)target) * (rgb[2] - rgb[0]));
    } else {
        double gain = 0.;
        OfxParamHandle p = NULL;
        if (g_paramSuite->paramGetHandle((OfxParamSetHandle)inst, "gain", &p, NULL) ||
            g_paramSuite->paramGetValueAtTime(p, t, &gain))
            return kOfxStatFailed;
        if (gain > .7) return kOfxStatFailed;
        rgb[0] = rgb[1] = rgb[2] = (float)(t / 32. + gain);
    }
    OfxImageClipHandle out = NULL;
    OfxPropertySetHandle props = NULL, image = NULL;
    if (g_imageEffectSuite->clipGetHandle(inst, "Output", &out, &props) ||
        g_imageEffectSuite->clipGetImage(out, t, NULL, &image))
        return kOfxStatFailed;
    int bounds[4] = {0}, stride = 0;
    void *data = NULL;
    propGetPointer(image, kOfxImagePropData, 0, &data);
    propGetInt(image, kOfxImagePropRowBytes, 0, &stride);
    propGetIntN(image, kOfxImagePropBounds, 4, bounds);
    for (int y = 0; data && y < bounds[3] - bounds[1]; ++y) {
        float *row = (float *)((char *)data + y * stride);
        for (int x = 0; x < bounds[2] - bounds[0]; ++x) {
            /* On delivery frames, encode six bits per sample in monochrome
             * stripes so transfer functions and chroma subsampling cannot
             * hide a one-frame error. Keep the lower half as the RGB probe. */
            if (temporal && y < (bounds[3] - bounds[1]) / 2 && bounds[2] - bounds[0] >= 180) {
                int bit = 18 * x / (bounds[2] - bounds[0]);
                int id = (int)(rgb[bit / 6] * (temporal == 3 ? 128.f : 32.f) + 0.5f);
                float on = (float)((id >> (bit % 6)) & 1);
                row[4*x] = row[4*x+1] = row[4*x+2] = on;
            } else {
                memcpy(row + 4*x, rgb, sizeof(rgb));
            }
            row[4*x + 3] = 1.f;
        }
    }
    g_imageEffectSuite->clipReleaseImage(image);
    return data ? kOfxStatOK : kOfxStatFailed;
}

static OfxStatus timeCode(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    if (!strcmp(action, kOfxImageEffectActionRender))
        return codedRender((OfxImageEffectHandle)handle, in, 0);
    return mainEntry(action, handle, in, out);
}

static OfxStatus temporalFilter(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    if (!strcmp(action, kOfxImageEffectActionDescribeInContext))
        return describeFilter(handle, 0, 1);
    if (!strcmp(action, kOfxImageEffectActionGetFramesNeeded)) {
        double t = 0.;
        propGetDouble(in, kOfxPropTime, 0, &t);
        const double range[] = { t - 1., t + 1. };
        return propSetDoubleN(out, "OfxImageClipPropFrameRange_Source", 2, range);
    }
    if (!strcmp(action, kOfxImageEffectActionRender))
        return codedRender((OfxImageEffectHandle)handle, in, 1);
    return mainEntry(action, handle, in, out);
}

/* One stateful effect in each isolated ordered-render test process. */
static OfxStatus orderedFilter(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    static int active, next;
    double t = 0., last = 0.;
    if (!strcmp(action, kOfxActionDescribe) || !strcmp(action, kOfxImageEffectActionDescribeInContext)) {
        OfxStatus s = mainEntry(action, handle, in, out);
        g_propSuite->propSetInt((OfxPropertySetHandle)handle, "OfxImageEffectInstancePropSequentialRender", 0, 1);
        return s;
    }
    if (!strcmp(action, kOfxImageEffectActionBeginSequenceRender)) {
        if (active || propGetDouble(in, kOfxImageEffectPropFrameRange, 0, &t) ||
            propGetDouble(in, kOfxImageEffectPropFrameRange, 1, &last)) return kOfxStatFailed;
        active = 1;
        next = (int)(t + .5);
        interact_record("B %g %g\n", t, last);
        return kOfxStatOK;
    }
    if (!strcmp(action, kOfxImageEffectActionEndSequenceRender)) {
        interact_record("E\n");
        active = 0;
        return kOfxStatOK;
    }
    if (!strcmp(action, kOfxImageEffectActionRender)) {
        int sequential = 0;
        propGetDouble(in, kOfxPropTime, 0, &t);
        propGetInt(in, "OfxImageEffectPropSequentialRenderStatus", 0, &sequential);
        interact_record("F %g %d\n", t, sequential);
        if (!active || (int)(t + .5) != next++) return kOfxStatFailed;
        const char *path = marker_env("OAK_TEST_REFUSE");
        FILE *flag = path ? fopen(path, "r") : NULL;
        if (flag) {
            int mode = fgetc(flag);
            fclose(flag);
            if (mode == 'f' && t > 5.5) return kOfxStatFailed;
            if (mode == 'c') slow_sleep_ms(100);
        }
        return codedRender((OfxImageEffectHandle)handle, in, 2);
    }
    return mainEntry(action, handle, in, out);
}

/* General is preferred for the bare ID. Only Retimer has SourceTime. */
static OfxStatus retimerFilter(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    if (!strcmp(action, kOfxActionDescribe) || !strcmp(action, kOfxImageEffectActionDescribeInContext)) {
        const char *contexts[] = { "OfxImageEffectContextGeneral", "OfxImageEffectContextRetimer" };
        OfxStatus st = describeFilter(handle, 0, 1);
        if (st) return st;
        return propSetStringN(handle, kOfxImageEffectPropSupportedContexts, 2, contexts);
    }
    if (!strcmp(action, kOfxImageEffectActionGetFramesNeeded)) return kOfxStatReplyDefault;
    if (!strcmp(action, kOfxImageEffectActionRender))
        return codedRender((OfxImageEffectHandle)handle, in, 3);
    return mainEntry(action, handle, in, out);
}
static OfxStatus legacyFilter(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    if (!strcmp(action, kOfxActionDescribe) || !strcmp(action, kOfxImageEffectActionDescribeInContext)) {
        OfxStatus st = describeFilter(handle, 0, 1);
        if (st) return st;
        return propSetString(handle, kOfxImageEffectPropSupportedContexts, 0, "OfxImageEffectContextRetimer");
    }
    return retimerFilter(action, handle, in, out);
}
static OfxStatus maskFilter(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    if (!strcmp(action,kOfxActionDescribe) || !strcmp(action,kOfxImageEffectActionDescribeInContext)) {
        OfxPropertySetHandle props = NULL;
        OfxStatus st = describeFilter(handle, 0, 0);
        if (st) return st;
        if (g_imageEffectSuite->clipDefine((OfxImageEffectHandle)handle, "MatteA", &props)) return kOfxStatFailed;
        g_propSuite->propSetInt(props, "OfxImageClipPropOptional", 0, 1);
        g_propSuite->propSetInt(props, "OfxImageClipPropIsMask", 0, 1);
        return propSetString(props, kOfxImageEffectPropSupportedComponents, 0, kOfxImageComponentAlpha);
    }
    if (!strcmp(action,kOfxImageEffectActionRender))
        return codedRender((OfxImageEffectHandle)handle, in, 4);
    return mainEntry(action, handle, in, out);
}
static OfxStatus badMaskFilter(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    if (!strcmp(action, kOfxImageEffectActionGetFramesNeeded)) {
        const double range[] = { 0., 1000000. };
        return propSetDoubleN(out, "OfxImageClipPropFrameRange_MatteA", 2, range);
    }
    OfxStatus st = maskFilter(action, handle, in, out);
    if (!strcmp(action,kOfxActionDescribe) || !strcmp(action,kOfxImageEffectActionDescribeInContext))
        g_propSuite->propSetInt((OfxPropertySetHandle)handle, kOfxImageEffectPropTemporalClipAccess, 0, 1);
    return st;
}
#include "ofxMultiThread.h"
typedef struct {
    OfxImageClipHandle clip;
    double t;
    int w, h, ok[2];
} GridWorker;
static void gridWorker(unsigned int i, unsigned int n, void *arg) {
    GridWorker *job=(GridWorker *)arg;
    OfxPropertySetHandle img=NULL;
    int b[4]={0};
    if (i>=2 || n!=2 || g_imageEffectSuite->clipGetImage(job->clip,job->t,NULL,&img)) return;
    propGetIntN(img,kOfxImagePropBounds,4,b);
    job->ok[i]=b[2]==job->w && b[3]==job->h;
    g_imageEffectSuite->clipReleaseImage(img);
}
static OfxStatus gridEntry(const char *action, const void *handle, OfxPropertySetHandle in, OfxPropertySetHandle out, int nativeOnly)
{
    if (!strcmp(action,kOfxActionDescribe) || !strcmp(action,kOfxImageEffectActionDescribeInContext)) {
        OfxStatus st = nativeOnly ? maskFilter(action,handle,in,out) : describeFilter(handle, 0, 0);
        g_propSuite->propSetInt(handle, "OfxImageEffectPropSupportsMultiResolution", 0, !nativeOnly);
        g_propSuite->propSetInt(handle, "OfxImageEffectPropSupportsTiles", 0, 0);
        return st;
    }
    if (strcmp(action,kOfxImageEffectActionRender)) return mainEntry(action, handle, in, out);
    OfxImageEffectHandle inst = (OfxImageEffectHandle)handle;
    OfxImageClipHandle source = NULL, dest = NULL;
    OfxPropertySetHandle src = NULL, dst = NULL;
    int window[4]={0}, bounds[4]={0}, stride=0;
    double scale[2]={0}, t=0, par=0, sx=0;
    OfxRectD region={40.5,20.5,681.,401.}, rod={0};
    if (propGetDouble(in,kOfxPropTime,0,&t) ||
        g_propSuite->propGetDoubleN(in,kOfxImageEffectPropRenderScale,2,scale) ||
        propGetIntN(in,"OfxImageEffectPropRenderWindow",4,window) ||
        g_imageEffectSuite->clipGetHandle(inst,"Source",&source,NULL) ||
        g_imageEffectSuite->clipGetHandle(inst,"Output",&dest,NULL) ||
        g_imageEffectSuite->clipGetRegionOfDefinition(source,t,&rod) ||
        g_imageEffectSuite->clipGetImage(source,t,&region,&src)) return kOfxStatFailed;
    propGetIntN(src,kOfxImagePropBounds,4,bounds);
    propGetDouble(src,kOfxImagePropPixelAspectRatio,0,&par);
    propGetDouble(src,kOfxImageEffectPropRenderScale,0,&sx);
    int correct=1;
    if (!nativeOnly && window[2]==160 && t>7.99 && t<8.01) {
        float *data=NULL;
        propGetPointer(src,kOfxImagePropData,0,(void **)&data);
        correct=data && bounds[2]>=160 && data[4*40]<0.1f && data[4*120]>0.9f;
    }
    g_imageEffectSuite->clipReleaseImage(src);
    if (!correct) return kOfxStatFailed;
    GridWorker job={source,t,window[2],window[3],{0,0}};
    const OfxMultiThreadSuiteV1 *threads=(const OfxMultiThreadSuiteV1 *)g_host->fetchSuite(g_host->host,kOfxMultiThreadSuite,1);
    if (!threads || threads->multiThread(gridWorker,2,&job) || !job.ok[0] || !job.ok[1]) return kOfxStatFailed;
    if (nativeOnly) {
        OfxImageClipHandle mask=NULL;
        OfxPropertySetHandle matte=NULL;
        double aspect=0;
        int b[4]={0};
        float *alpha=NULL;
        if (g_imageEffectSuite->clipGetHandle(inst,"MatteA",&mask,NULL) ||
            g_imageEffectSuite->clipGetImage(mask,t,&region,&matte)) return kOfxStatFailed;
        propGetDouble(matte,kOfxImagePropPixelAspectRatio,0,&aspect);
        propGetIntN(matte,kOfxImagePropBounds,4,b);
        propGetPointer(matte,kOfxImagePropData,0,(void **)&alpha);
        correct=alpha && aspect==1.25 && b[2]==640 && b[3]==360 && alpha[100]<0.01f && alpha[140]>0.99f && alpha[500]>0.99f && alpha[540]<0.01f;
        g_imageEffectSuite->clipReleaseImage(matte);
        if (!correct) return kOfxStatFailed;
    }
    int w=window[2], h=window[3];
    if (window[0] || window[1] || w<=0 || h<=0 || scale[0]*640!=w || scale[1]*360!=h ||
        (nativeOnly && (w!=640 || h!=360)) || memcmp(bounds,window,sizeof(bounds)) ||
        sx!=scale[0] || par!=1. || rod.x2!=640. || rod.y2!=360.) {
        fprintf(stderr,"grid %d %d %d scale %g %g sx %g PAR %g rod %g %g bounds %d %d\n",
                nativeOnly,w,h,scale[0],scale[1],sx,par,rod.x2,rod.y2,bounds[2],bounds[3]);
        return kOfxStatFailed;
    }
    if (g_imageEffectSuite->clipGetImage(dest,t,NULL,&dst)) return kOfxStatFailed;
    void *data=NULL;
    propGetPointer(dst,kOfxImagePropData,0,&data);
    propGetInt(dst,kOfxImagePropRowBytes,0,&stride);
    propGetIntN(dst,kOfxImagePropBounds,4,bounds);
    propGetDouble(dst,kOfxImagePropPixelAspectRatio,0,&par);
    int valid=data && !memcmp(window,bounds,sizeof(bounds)) && par==1.25 && stride>=16*w;
    for (int y=0; valid && y<h; y++) {
        float *row=(float *)((char *)data+y*stride);
        for (int x=0; x<w; x++) {
            row[4*x]=row[4*x+1]=row[4*x+2]=(float)((x*8/w+y*6/h)%2);
            row[4*x+3]=1.f;
        }
    }
    g_imageEffectSuite->clipReleaseImage(dst);
    return valid ? kOfxStatOK : kOfxStatFailed;
}
static OfxStatus gridFilter(const char *a,const void *h,OfxPropertySetHandle i,OfxPropertySetHandle o)
{ return gridEntry(a,h,i,o,0); }
static OfxStatus nativeFilter(const char *a,const void *h,OfxPropertySetHandle i,OfxPropertySetHandle o)
{ return gridEntry(a,h,i,o,1); }
static const OfxPlugin grid = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.grid", 1, 0, setHost, gridFilter };
static const OfxPlugin native = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.native", 1, 0, setHost, nativeFilter };
static const OfxPlugin badMask = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.badmask", 1, 0, setHost, badMaskFilter };
static const OfxPlugin maskPlugin = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.mask", 1, 0, setHost, maskFilter };

static const OfxPlugin legacy = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.legacy", 1, 0, setHost, legacyFilter };
static const OfxPlugin retimer = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.retime", 1, 0, setHost, retimerFilter };

static const OfxPlugin ordered = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.ordered", 1, 0, setHost, orderedFilter };

static const OfxPlugin coded = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.code", 1, 0, setHost, timeCode };
static const OfxPlugin temporal = { kOfxImageEffectPluginApi, 1, "org.oak.test-plugin.temporal", 1, 0, setHost, temporalFilter };

/* An F32 ramp followed by depth-only copy effects. Reject unexpected
 * negotiation before touching any buffer. The identity variant must never
 * receive a render call. */
static OfxStatus depthEntry(const char *action,const void *handle,OfxPropertySetHandle in,
                            OfxPropertySetHandle out,const char *depth,int bytes,int mode)
{
    if (!strcmp(action,kOfxActionDescribe) || !strcmp(action,kOfxImageEffectActionDescribeInContext)) {
        OfxStatus st=describeFilter(handle,0,0);
        if (st) return st;
        return propSetString(handle,"OfxImageEffectPropSupportedPixelDepths",0,depth);
    }
    if (!strcmp(action,kOfxImageEffectActionGetClipPreferences)) {
        setClipPref(out,"OfxImageClipPropDepth","Source",depth);
        setClipPref(out,"OfxImageClipPropDepth","Output",depth);
        return kOfxStatOK;
    }
    if (!strcmp(action,"OfxImageEffectActionIsIdentity") && mode==2) {
        double t=0;
        if (propGetDouble(in,kOfxPropTime,0,&t)) return kOfxStatFailed;
        g_propSuite->propSetDouble(out,kOfxPropTime,0,t);
        return propSetString(out,"OfxPropName",0,"Source");
    }
    if (strcmp(action,kOfxImageEffectActionRender)) return mainEntry(action,handle,in,out);
    if (mode==2) return kOfxStatFailed;
    const char *names[]={"Source","Output"};
    OfxPropertySetHandle img[2]={NULL,NULL};
    void *data[2]={NULL,NULL};
    int stride[2]={0},bounds[2][4]={{0}};
    double t=0;
    OfxStatus rc=kOfxStatFailed;
    if (propGetDouble(in,kOfxPropTime,0,&t)) return rc;
    for (int i=0;i<2;i++) {
        char *actual=NULL, *comps=NULL;
        OfxImageClipHandle clip=NULL;
        if (g_imageEffectSuite->clipGetHandle((OfxImageEffectHandle)handle,names[i],&clip,NULL) ||
            g_imageEffectSuite->clipGetImage(clip,t,NULL,&img[i]) ||
            g_propSuite->propGetString(img[i],"OfxImageEffectPropPixelDepth",0,&actual) ||
            !actual || strcmp(actual,depth) ||
            g_propSuite->propGetString(img[i],kOfxImageEffectPropComponents,0,&comps) ||
            !comps || strcmp(comps,kOfxImageComponentRGBA) ||
            propGetPointer(img[i],kOfxImagePropData,0,&data[i]) || !data[i] ||
            propGetInt(img[i],kOfxImagePropRowBytes,0,&stride[i]) ||
            propGetIntN(img[i],kOfxImagePropBounds,4,bounds[i]) ||
            bounds[i][0] || bounds[i][1] || stride[i]<4*bytes*bounds[i][2]) goto done;
    }
    if (memcmp(bounds[0],bounds[1],sizeof(bounds[0]))) goto done;
    for (int y=0;y<bounds[0][3];y++) {
        int w=bounds[0][2];
        char *row=(char *)data[1]+y*stride[1];
        if (mode==1) {
            float *dst=(float *)row;
            for (int x=0;x<w;x++) {
                dst[4*x]=x<2 ? 0.f : (float)x/(float)w;
                dst[4*x+1]=x<2 ? 0.f : 0.3333f;
                dst[4*x+2]=x<2 ? 0.f : 1.375f;
                dst[4*x+3]=x<2 ? 0.f : (x<w/2 ? 0.5f : 1.f);
            }
        } else memcpy(row,(char *)data[0]+y*stride[0],4*w*bytes);
    }
    rc=kOfxStatOK;
done:
    for (int i=0;i<2;i++) if (img[i]) g_imageEffectSuite->clipReleaseImage(img[i]);
    return rc;
}
#define DEPTH_ENTRY(name,depth,bytes,mode) \
static OfxStatus name##Entry(const char *a,const void *h,OfxPropertySetHandle i,OfxPropertySetHandle o) \
{ return depthEntry(a,h,i,o,"OfxBitDepth" #depth,bytes,mode); } \
static const OfxPlugin name##Plugin={kOfxImageEffectPluginApi,1,"org.oak.test-plugin." #name,1,0,setHost,name##Entry};
DEPTH_ENTRY(ramp,Float,4,1)
DEPTH_ENTRY(bytecopy,Byte,1,0)
DEPTH_ENTRY(shortcopy,Short,2,0)
DEPTH_ENTRY(halfcopy,Half,2,0)
DEPTH_ENTRY(floatcopy,Float,4,0)
DEPTH_ENTRY(byteidentity,Byte,1,2)

#include "backend.h"
#include "intent.h"
static OfxParamHandle animation_param(const void *handle, const char *name)
{
    OfxParamHandle param = NULL;
    if (g_paramSuite->paramGetHandle((OfxParamSetHandle)handle, name, &param, NULL) != kOfxStatOK)
        return NULL;
    return param;
}
static OfxStatus getClipPixels(OfxImageClipHandle clip, double time, OfxPropertySetHandle *image,
                               float **data, int *rowBytes, int bounds[4])
{
    void *ptr = NULL;
    OfxStatus st = g_imageEffectSuite->clipGetImage(clip, time, NULL, image);
    if (st != kOfxStatOK)
        return st;
    propGetPointer(*image, kOfxImagePropData, 0, &ptr);
    propGetInt(*image, kOfxImagePropRowBytes, 0, rowBytes);
    propGetIntN(*image, kOfxImagePropBounds, 4, bounds);
    *data = (float *)ptr;
    return kOfxStatOK;
}
#include "../../../../quercus-engine/crates/quercus-ofx-plugin/cbits/interactive_fixtures.h"
#include "animation.h"
OfxExport int OfxGetNumberOfPlugins(void)
{
    return 28;
}

OfxExport OfxPlugin *OfxGetPlugin(int nth)
{
    if (nth == 0)
        return (OfxPlugin *)&test_plugin;
    if (nth == 1)
        return (OfxPlugin *)&test_plugin_gl;
    if (nth == 2)
        return (OfxPlugin *)&test_plugin_id;
    if (nth == 3)
        return (OfxPlugin *)&test_plugin_interact;
    if (nth == 5) return (OfxPlugin *)&coded;
    if (nth == 25) return (OfxPlugin *)&tracker;
    if (nth == 26) return (OfxPlugin *)&paint;
    if (nth == 27) return (OfxPlugin *)&animationPlugin;
    if (nth == 24) return (OfxPlugin *)&intentPlugin;
    if (nth == 20) return (OfxPlugin *)&clcopyPlugin;
    if (nth == 21) return (OfxPlugin *)&clonlyPlugin;
    if (nth == 22) return (OfxPlugin *)&clfailPlugin;
    if (nth == 23) return (OfxPlugin *)&cudacopyPlugin;
    if (nth == 14) return (OfxPlugin *)&rampPlugin;
    if (nth == 15) return (OfxPlugin *)&bytecopyPlugin;
    if (nth == 16) return (OfxPlugin *)&shortcopyPlugin;
    if (nth == 17) return (OfxPlugin *)&halfcopyPlugin;
    if (nth == 18) return (OfxPlugin *)&floatcopyPlugin;
    if (nth == 19) return (OfxPlugin *)&byteidentityPlugin;
    if (nth == 12) return (OfxPlugin *)&grid;
    if (nth == 13) return (OfxPlugin *)&native;
    if (nth == 11) return (OfxPlugin *)&badMask;
    if (nth == 10) return (OfxPlugin *)&maskPlugin;
    if (nth == 9) return (OfxPlugin *)&legacy;
    if (nth == 8) return (OfxPlugin *)&retimer;
    if (nth == 7) return (OfxPlugin *)&ordered;
    if (nth == 6) return (OfxPlugin *)&temporal;
    if (nth == 4)
        return (OfxPlugin *)&test_plugin_slow;
    return NULL;
}

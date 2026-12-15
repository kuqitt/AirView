// SPDX-License-Identifier: GPL-3.0-or-later
// One Android stream per process. No network access, shell or file playback:
// stdin is the approved client's bounded packet stream plus local volume commands.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <string.h>
#include <gst/app/gstappsrc.h>
#include <gst/app/gstappsink.h>
#include <gst/video/video.h>

enum { VIDEO = 1, AUDIO, HEARTBEAT, STOP, VOLUME };
enum { HEADER = 64, MAX_PIXELS = 1920 * 1080, MAX_VIDEO = 4 * 1024 * 1024, MAX_AUDIO = 64 * 1024 };

typedef struct {
    GstElement *pipeline;
    GstAppSrc *src;
    GstElement *gain;
    gint failed;
    gboolean started;
} Stream;

static Stream video, audio;
static LONG *slot;
static GMutex events;
static int volume = 100;

// Both streaming threads can publish an event. Never log the packet, command
// line, device name or free-form diagnostics returned by a codec.
static void announce(Stream *stream, gboolean failed) {
    g_mutex_lock(&events);
    if (!g_atomic_int_get(&stream->failed) && (failed || !stream->started)) {
        if (failed) g_atomic_int_set(&stream->failed, TRUE);
        else stream->started = TRUE;
        puts(stream == &video ? (failed ? "ERROR" : "VIDEO") : (failed ? "SILENT" : "AUDIO"));
        fflush(stdout);
    }
    g_mutex_unlock(&events);
}

static GstBusSyncReply message(GstBus *bus, GstMessage *msg, gpointer data) {
    (void)bus;
    if (GST_MESSAGE_TYPE(msg) == GST_MESSAGE_ERROR) announce(data, TRUE);
    gst_message_unref(msg);
    return GST_BUS_DROP;
}

// MirrorFrames.cs accepts only an even sequence observed before AND after
// copying the slot. A single appsink streaming thread owns the writes.
static GstFlowReturn frame(GstAppSink *sink, gpointer data) {
    (void)data;
    GstSample *sample = gst_app_sink_pull_sample(sink);
    if (!sample) return GST_FLOW_EOS;
    GstVideoInfo info;
    GstVideoFrame image;
    GstFlowReturn result = GST_FLOW_ERROR;
    if (gst_video_info_from_caps(&info, gst_sample_get_caps(sample)) &&
        GST_VIDEO_INFO_FORMAT(&info) == GST_VIDEO_FORMAT_BGRA &&
        info.width > 0 && info.height > 0 && info.width <= 1920 && info.height <= 1920 &&
        info.width * info.height <= MAX_PIXELS &&
        gst_video_frame_map(&image, &info, gst_sample_get_buffer(sample), GST_MAP_READ)) {
        const guint8 *pixels = GST_VIDEO_FRAME_PLANE_DATA(&image, 0);
        gint stride = GST_VIDEO_FRAME_PLANE_STRIDE(&image, 0), row = info.width * 4;
        if (pixels && (stride >= row || stride <= -row)) {
            guint8 *target = (guint8 *)slot + HEADER;
            InterlockedIncrement(slot);
            slot[1] = info.width;
            slot[2] = info.height;
            slot[3] = row;
            if (stride == row) memcpy(target, pixels, row * info.height);
            else for (int y = 0; y < info.height; ++y)
                memcpy(target + y * row, pixels + (gssize)y * stride, row);
            InterlockedIncrement(slot);
            result = GST_FLOW_OK;
            announce(&video, FALSE);
        }
        gst_video_frame_unmap(&image);
    }
    gst_sample_unref(sample);
    if (result != GST_FLOW_OK) announce(&video, TRUE);
    return result;
}

// Observe decoded PCM at the device, not merely compressed input at appsrc.
static GstPadProbeReturn sound(GstPad *pad, GstPadProbeInfo *info, gpointer data) {
    (void)pad; (void)info; (void)data;
    announce(&audio, FALSE);
    return GST_PAD_PROBE_REMOVE;
}

static void close_stream(Stream *s) {
    if (!s->pipeline) return;
    gst_element_set_state(s->pipeline, GST_STATE_NULL);
    gst_clear_object(&s->src);
    gst_clear_object(&s->gain);
    gst_clear_object(&s->pipeline);
}

static gboolean open_stream(Stream *s) {
    // MediaCodec supplies complete Annex B access units; a second SPS+PPS
    // renegotiates caps in the same pipeline when the phone changes orientation.
    const char *description = s == &video ?
        "appsrc name=input is-live=true format=time do-timestamp=true max-buffers=5 max-bytes=4194304 block=true "
        "caps=video/x-h264,stream-format=byte-stream,alignment=au ! h264parse ! "
        "video/x-h264,width=[1,1920],height=[1,1920] ! avdec_h264 max-threads=4 thread-type=slice ! "
        "videoconvert ! video/x-raw,format=BGRA ! appsink name=output sync=false async=false "
        "max-buffers=1 enable-last-sample=false wait-on-eos=false" :
        "appsrc name=input is-live=true format=time do-timestamp=true max-buffers=12 leaky-type=downstream "
        "caps=audio/mpeg,mpegversion=4,stream-format=adts ! aacparse ! avdec_aac ! audioconvert ! "
        "audioresample ! volume name=gain ! wasapisink name=output low-latency=true sync=false async=false";
    GError *error = NULL;
    s->pipeline = gst_parse_launch_full(description, NULL, GST_PARSE_FLAG_FATAL_ERRORS, &error);
    if (error || !s->pipeline) { g_clear_error(&error); return FALSE; }
    GstBus *bus = gst_element_get_bus(s->pipeline);
    gst_bus_set_sync_handler(bus, message, s, NULL);
    gst_object_unref(bus);
    s->src = GST_APP_SRC(gst_bin_get_by_name(GST_BIN(s->pipeline), "input"));
    GstElement *sink = gst_bin_get_by_name(GST_BIN(s->pipeline), "output");
    if (s == &video) {
        GstAppSinkCallbacks callbacks = { .new_sample = frame };
        gst_app_sink_set_callbacks(GST_APP_SINK(sink), &callbacks, NULL, NULL);
    } else {
        s->gain = gst_bin_get_by_name(GST_BIN(s->pipeline), "gain");
        g_object_set(s->gain, "volume", volume / 100.0, NULL);
        GstPad *pad = gst_element_get_static_pad(sink, "sink");
        gst_pad_add_probe(pad, GST_PAD_PROBE_TYPE_BUFFER, sound, NULL, NULL);
        gst_object_unref(pad);
    }
    gst_object_unref(sink);
    return gst_element_set_state(s->pipeline, GST_STATE_PLAYING) != GST_STATE_CHANGE_FAILURE;
}

// ReadFile handles split pipe writes without stdio readahead or CRLF conversion.
// EOF between packets is normal; an interrupted header or payload is not.
static int receive(guint8 *dst, DWORD length) {
    DWORD total = 0;
    while (total < length) {
        DWORD n = 0;
        if (!ReadFile(GetStdHandle(STD_INPUT_HANDLE), dst + total, length - total, &n, NULL))
            return !total && GetLastError() == ERROR_BROKEN_PIPE ? 0 : -1;
        if (!n) return total ? -1 : 0;
        total += n;
    }
    return 1;
}

static gboolean play(void) {
    guint8 header[5];
    while (!g_atomic_int_get(&video.failed)) {
        int result = receive(header, sizeof(header));
        if (result <= 0) return result == 0;
        guint8 type = header[0];
        guint32 length = GST_READ_UINT32_BE(header + 1);
        if (type == STOP) return !length;
        if (type == HEARTBEAT && !length) continue;
        if (type == VOLUME && length == 1) {
            if (receive(header, 1) != 1 || header[0] > 100) return FALSE;
            volume = header[0];
            if (audio.gain) g_object_set(audio.gain, "volume", volume / 100.0, NULL);
            continue;
        }
        if (!length || (type != VIDEO && type != AUDIO) ||
            length > (type == VIDEO ? MAX_VIDEO : MAX_AUDIO)) return FALSE;
        guint8 *payload = g_try_malloc(length);
        if (!payload || receive(payload, length) != 1) { g_free(payload); return FALSE; }
        Stream *s = type == VIDEO ? &video : &audio;
        if (s == &audio) {
            // Don't open a playback endpoint for clients without system audio.
            if (!s->pipeline && !g_atomic_int_get(&s->failed) && !open_stream(s)) announce(s, TRUE);
            if (g_atomic_int_get(&s->failed)) {
                close_stream(s);
                g_free(payload);
                continue;
            }
        }
        GstBuffer *buffer = gst_buffer_new_wrapped(payload, length);
        if (gst_app_src_push_buffer(s->src, buffer) != GST_FLOW_OK) announce(s, TRUE);
    }
    return FALSE;
}

static gboolean map_frames(const char *name) {
    const char prefix[] = "Local\\AirViewFrames_";
    if (!g_str_has_prefix(name, prefix) || strlen(name) != sizeof(prefix) - 1 + 32 ||
        strspn(name + sizeof(prefix) - 1, "0123456789abcdef") != 32) return FALSE;
    HANDLE handle = OpenFileMappingA(FILE_MAP_WRITE, FALSE, name);
    if (!handle) return FALSE;
    slot = MapViewOfFile(handle, FILE_MAP_WRITE, 0, 0, HEADER + MAX_PIXELS * 4);
    CloseHandle(handle);
    return slot != NULL;
}

int main(int argc, char **argv) {
    gboolean success = FALSE;
    if (argc == 2 && map_frames(argv[1]) && gst_init_check(NULL, NULL, NULL)) {
        gst_debug_set_active(FALSE);
        if (open_stream(&video) && !g_atomic_int_get(&video.failed)) {
            puts("READY");
            fflush(stdout);
            success = play();
        }
        close_stream(&audio);
        close_stream(&video);
    }
    if (slot) UnmapViewOfFile(slot);
    if (!success) announce(&video, TRUE);
    return g_atomic_int_get(&video.failed) ? 1 : 0;
}

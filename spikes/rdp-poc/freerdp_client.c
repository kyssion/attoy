#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>
#include <freerdp/freerdp.h>
#include <freerdp/settings.h>
#include <freerdp/gdi/gdi.h>
#include <freerdp/input.h>

static void log_error(const char* what) { fprintf(stderr, "ERR: %s\n", what); }
static BOOL post_connect(freerdp* instance) {
    if (!gdi_init(instance, PIXEL_FORMAT_BGRA32)) return FALSE;
    fprintf(stderr, "GDI_INIT_OK\n");
    return TRUE;
}
static void post_disconnect(freerdp* instance) { gdi_free(instance); }

int main(int argc, char** argv) {
    if (argc < 3) { fprintf(stderr, "usage: %s host port\n", argv[0]); return 2; }
    const char* host = argv[1];
    int port = atoi(argv[2]);
    freerdp* instance = freerdp_new();
    if (!instance) { log_error("freerdp_new"); return 3; }
    instance->ContextSize = sizeof(rdpContext);
    if (!freerdp_context_new(instance)) { log_error("context_new"); return 3; }
    rdpSettings* s = instance->context->settings;
    if (!s) { log_error("settings"); return 3; }
    freerdp_settings_set_string(s, FreeRDP_ServerHostname, host);
    freerdp_settings_set_uint32(s, FreeRDP_ServerPort, (UINT32)port);
    freerdp_settings_set_string(s, FreeRDP_Username, "alice");
    freerdp_settings_set_string(s, FreeRDP_Password, "alice-secret");
    freerdp_settings_set_string(s, FreeRDP_Domain, "");
    freerdp_settings_set_bool(s, FreeRDP_IgnoreCertificate, TRUE);
    freerdp_settings_set_bool(s, FreeRDP_NlaSecurity, TRUE);
    freerdp_settings_set_bool(s, FreeRDP_TlsSecurity, TRUE);
    freerdp_settings_set_bool(s, FreeRDP_RdpSecurity, FALSE);
    freerdp_settings_set_uint32(s, FreeRDP_DesktopWidth, 640);
    freerdp_settings_set_uint32(s, FreeRDP_DesktopHeight, 480);
    freerdp_settings_set_uint32(s, FreeRDP_ColorDepth, 32);
    freerdp_settings_set_bool(s, FreeRDP_Authentication, TRUE);
    freerdp_settings_set_bool(s, FreeRDP_NegotiateSecurityLayer, TRUE);
    instance->PostConnect = post_connect;
    instance->PostDisconnect = post_disconnect;
    if (!freerdp_connect(instance)) {
        fprintf(stderr, "ERR: connect failed: %u\n", freerdp_get_last_error(instance->context));
        return 4;
    }
    fprintf(stderr, "CONNECTED\n");
    // Wait for the 1x1 bitmap pixel (BGRA color 0xFF1ADB20 => R=0x20,G=0xDB,B=0x1A,A=0xFF)
    rdpGdi* gdi = instance->context->gdi;
    int got = 0;
    for (int i = 0; i < 300; i++) {
        if (gdi && gdi->primary_buffer) {
            const unsigned char* p = gdi->primary_buffer;
            UINT32 stride = gdi->stride;
            if (stride == 0) stride = (UINT32)gdi->width * 4;
            if (p[0] == 0x20 && p[1] == 0xDB && p[2] == 0x1A) { got = 1; break; }
        }
        freerdp_check_event_handles(instance->context);
        usleep(20000);
    }
    if (!got) { log_error("bitmap not received"); freerdp_disconnect(instance); return 5; }
    fprintf(stderr, "BITMAP_OK\n");
    rdpInput* input = instance->context->input;
    if (!input) { log_error("no input"); return 6; }
    // Send key down/up A (scancode 0x1E) and mouse move/button.
    BOOL k1 = freerdp_input_send_keyboard_event(input, 0x0000, 0x1E);
    BOOL k2 = freerdp_input_send_keyboard_event(input, 0x0001, 0x1E);
    BOOL m1 = freerdp_input_send_mouse_event(input, PTR_FLAGS_MOVE, 10, 20);
    usleep(300000);
    fprintf(stderr, "INPUT_SENT k1=%d k2=%d m1=%d\n", k1, k2, m1);
    freerdp_disconnect(instance);
    freerdp_context_free(instance);
    freerdp_free(instance);
    return (k1 && k2 && m1) ? 0 : 7;
}

package rdp

import (
	"os"
	"os/exec"
	"strconv"
	"testing"
	"time"
)

// TestFreeRdpTlsNlaBitmapInputPoc runs the FreeRDP native client against the
// local TLS+NLA scripted RDP server: the server verifies the NLA credentials,
// sends a 1x1 bitmap, and records keyboard/mouse input PDUs sent by FreeRDP.
func TestFreeRdpTlsNlaBitmapInputPoc(t *testing.T) {
	if os.Getenv("ATTOY_RDP_POC") != "1" {
		t.Skip("set ATTOY_RDP_POC=1 and ATTOY_FREERDP_POC_CLIENT to run")
	}
	clientBin := os.Getenv("ATTOY_FREERDP_POC_CLIENT")
	if clientBin == "" {
		t.Fatal("ATTOY_FREERDP_POC_CLIENT is required")
	}
	cert := newRigCertificate(t)
	server := newRigServer(t, cert, []rigScript{{logon: [3]string{"", rigUser, rigSecret}}}, true)
	host, port := server.addr()
	cmd := exec.Command(clientBin, host, strconv.Itoa(port))
	out, err := cmd.CombinedOutput()
	t.Logf("FreeRDP PoC client output:\n%s", out)
	if err != nil {
		t.Fatalf("FreeRDP PoC client failed: %v", err)
	}
	deadline := time.Now().Add(3 * time.Second)
	var sawKeyboard, sawMouse bool
	for time.Now().Before(deadline) && (!sawKeyboard || !sawMouse) {
		select {
		case frame := <-server.inputFrames:
			for i := 0; i+6 <= len(frame); i++ {
				if frame[i] == 0x04 && frame[i+1] == 0x00 && frame[i+2] == 0x00 && frame[i+3] == 0x00 &&
					frame[i+4] == 0x1E && frame[i+5] == 0x00 {
					sawKeyboard = true
				}
				if i+4 <= len(frame) && frame[i] == 0x01 && frame[i+1] == 0x80 &&
					frame[i+2] == 0x00 && frame[i+3] == 0x08 {
					sawMouse = true
				}
			}
		case <-time.After(50 * time.Millisecond):
		}
	}
	connections := server.connections()
	if len(connections) == 0 {
		t.Fatal("server accepted no connection")
	}
	if got := connections[0].logon; got != [3]string{"", rigUser, rigSecret} {
		t.Fatalf("NLA credentials = %#v, want alice/secret", got)
	}
	if !sawKeyboard {
		t.Fatal("server did not receive the FreeRDP keyboard input (scancode 0x1E)")
	}
	if !sawMouse {
		t.Fatal("server did not receive the FreeRDP mouse input")
	}
	t.Logf("POC_OK: TLS+NLA authenticated %q, bitmap rendered, keyboard scancode 0x1E and mouse input received", connections[0].logon[1])
}

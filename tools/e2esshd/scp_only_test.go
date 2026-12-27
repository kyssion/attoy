package main

import (
	"fmt"
	"reflect"
	"testing"
)

func TestScpOnlyAllowsOnlyFixtureCommands(t *testing.T) {
	root := "/tmp/fixture"
	allowed := map[string][]string{
		`scp -f -r -p -- '/tmp/fixture/docs'`:        {"scp", "-f", "-r", "-p", "--", "/tmp/fixture/docs"},
		`scp -t -p -- 'sub dir'`:                     {"scp", "-t", "-p", "--", "/tmp/fixture/sub dir"},
		`rm -- '/tmp/fixture/it'\''s'`:               {"rm", "--", "/tmp/fixture/it's"},
		`mkdir -p -- '/tmp/fixture/new'`:             {"mkdir", "-p", "--", "/tmp/fixture/new"},
		`chmod 0640 -- '/tmp/fixture/alpha.txt'`:     {"chmod", "0640", "/tmp/fixture/alpha.txt"},
		`ln -s -- '../anywhere' '/tmp/fixture/link'`: {"ln", "-s", "--", "../anywhere", "/tmp/fixture/link"},
	}
	for command, want := range allowed {
		got, ok := scpCommand(root, command)
		if !ok || !reflect.DeepEqual(got[0], want) {
			t.Errorf("%s: got %v %v, want %v", command, got, ok, want)
		}
	}
	overwriteRoot := t.TempDir()
	source := overwriteRoot + "/src.txt"
	target := overwriteRoot + "/dst.txt"
	overwriteCommand := fmt.Sprintf(
		`if [ -e '%s' ] || [ -L '%s' ]; then if [ -d '%s' ]; then echo "rename: destination is a directory" >&2; exit 1; fi; if [ -d '%s' ] && [ ! -L '%s' ]; then echo "rename: directory overwrite not supported" >&2; exit 1; fi; rm -f -- '%s' || exit 1; fi; mv -- '%s' '%s'`,
		target, target, target, source, source, target, source, target)
	got, ok := scpCommand(overwriteRoot, overwriteCommand)
	want := []string{"mv", "--", source, target}
	if !ok || !reflect.DeepEqual(got[0], want) {
		t.Errorf("overwrite rename: got %v %v, want %v", got, ok, want)
	}
	for _, command := range []string{
		`rm -- '/etc/passwd'`,
		`scp -f -- '../outside'`,
		`scp -f -- '/tmp/fixture/../outside'`,
		`rm -- '/tmp/fixture/a'; id`,
		`rm -- $(id)`,
		`cat '/tmp/fixture/alpha.txt'`,
		`scp -S evil -f -- '/tmp/fixture/a'`,
		`ls -lAn -- '/tmp/fixture' | sh`,
		`mkdir -p -- '/tmp/fixture/a' '/etc/b'`,
		fmt.Sprintf(`if [ -e '%s' ] || [ -L '%s' ]; then if [ -d '%s' ]; then echo "rename: destination is a directory" >&2; exit 1; fi; if [ -d '%s' ] && [ ! -L '%s' ]; then echo "rename: directory overwrite not supported" >&2; exit 1; fi; rm -f -- '%s' || exit 1; fi; mv -- '%s' '/etc/passwd'`,
			target, target, target, source, source, target, source),
	} {
		if _, ok := scpCommand(root, command); ok {
			t.Errorf("%s was allowed", command)
		}
	}
}

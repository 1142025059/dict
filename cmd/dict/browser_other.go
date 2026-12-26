//go:build !windows

package main

import (
	"os/exec"
	"runtime"
)

func openBrowserURL(u string) {
	var name string
	var args []string
	if runtime.GOOS == "darwin" {
		name, args = "open", []string{u}
	} else {
		name, args = "xdg-open", []string{u}
	}
	_ = exec.Command(name, args...).Start()
}

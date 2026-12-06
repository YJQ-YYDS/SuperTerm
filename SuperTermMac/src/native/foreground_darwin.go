package main

import (
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync/atomic"
	"syscall"
	"time"
	"unsafe"
)

func foregroundShell(ctx context.Context, terminal *os.File, submitted *atomic.Uint64) {
	ticker := time.NewTicker(400 * time.Millisecond)
	defer ticker.Stop()

	lastPid := -1
	lastSubmission := uint64(0)
	lastShell := ""
	for {
		select {
		case <-ctx.Done():
			return
		case <-ticker.C:
		}
		pid, err := foregroundProcessGroup(terminal)
		if err != nil || pid <= 0 {
			continue
		}
		submission := submitted.Load()
		if lastPid == pid && lastSubmission == submission {
			continue
		}
		lastPid, lastSubmission = pid, submission
		psContext, cancel := context.WithTimeout(ctx, 500*time.Millisecond)
		output, err := exec.CommandContext(psContext, "/bin/ps", "-p", strconv.Itoa(pid), "-o", "comm=").Output()
		cancel()
		if err != nil {
			lastPid = -1
			continue
		}
		path := strings.TrimSpace(string(output))
		name := strings.TrimLeft(filepath.Base(path), "-")
		switch name {
		case "zsh", "bash", "sh", "fish", "ksh", "tcsh", "csh", "dash", "pwsh", "nu":
		default:
			// An application such as Vim can own the foreground briefly. Keep the shell title.
			continue
		}
		if !filepath.IsAbs(path) {
			if systemPath, err := exec.LookPath(name); err == nil && filepath.IsAbs(systemPath) {
				path = systemPath
			}
		}
		if !filepath.IsAbs(path) || strings.ContainsAny(path, "\r\n") || path == lastShell {
			continue
		}
		lastShell = path
		fmt.Fprintln(os.Stderr, "superterm-shell:"+path)
	}
}

func foregroundProcessGroup(terminal *os.File) (int, error) {
	conn, err := terminal.SyscallConn()
	if err != nil {
		return 0, err
	}
	var pid int32
	var callErr syscall.Errno
	err = conn.Control(func(fd uintptr) {
		_, _, callErr = syscall.Syscall(syscall.SYS_IOCTL, fd, uintptr(syscall.TIOCGPGRP), uintptr(unsafe.Pointer(&pid)))
	})
	if err != nil {
		return 0, err
	}
	if callErr != 0 {
		return 0, callErr
	}
	return int(pid), nil
}

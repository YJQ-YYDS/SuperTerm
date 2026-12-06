package main

import (
	"bytes"
	"context"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"strconv"
	"sync/atomic"
	"syscall"
	"time"

	"github.com/creack/pty"
)

func relayInput(terminal *os.File, submitted *atomic.Uint64) error {
	header := make([]byte, 5)
	payload := make([]byte, 128*1024)
	for {
		if _, err := io.ReadFull(os.Stdin, header); err != nil {
			return err
		}
		size := binary.LittleEndian.Uint32(header[1:])
		if size > uint32(len(payload)) {
			return errors.New("invalid PTY frame size")
		}
		frame := payload[:size]
		if _, err := io.ReadFull(os.Stdin, frame); err != nil {
			return err
		}
		switch header[0] {
		case 1:
			if _, err := terminal.Write(frame); err != nil {
				return err
			}
			if bytes.ContainsAny(frame, "\r\n") {
				submitted.Add(1)
			}
		case 2:
			if len(frame) != 4 {
				return errors.New("invalid PTY size frame")
			}
			size := &pty.Winsize{Cols: binary.LittleEndian.Uint16(frame), Rows: binary.LittleEndian.Uint16(frame[2:])}
			if size.Cols == 0 || size.Rows == 0 {
				return errors.New("invalid PTY dimensions")
			}
			if err := pty.Setsize(terminal, size); err != nil {
				return err
			}
		default:
			return errors.New("unknown PTY frame")
		}
	}
}

func run(args []string) error {
	if len(args) < 3 {
		return errors.New("expected columns, rows and an executable")
	}
	columns, columnErr := strconv.ParseUint(args[0], 10, 16)
	rows, rowErr := strconv.ParseUint(args[1], 10, 16)
	if columnErr != nil || rowErr != nil || columns == 0 || rows == 0 {
		return errors.New("invalid initial PTY dimensions")
	}
	child := exec.Command(args[2], args[3:]...)
	child.Env = append(os.Environ(), "TERM=xterm-256color", "COLORTERM=truecolor")
	terminal, err := pty.StartWithSize(child, &pty.Winsize{Cols: uint16(columns), Rows: uint16(rows)})
	if err != nil {
		return err
	}
	defer terminal.Close()
	monitor, stopMonitor := context.WithCancel(context.Background())
	defer stopMonitor()
	var submitted atomic.Uint64
	go foregroundShell(monitor, terminal, &submitted)
	inputDone := make(chan error, 1)
	outputDone := make(chan error, 1)
	childDone := make(chan error, 1)
	go func() { inputDone <- relayInput(terminal, &submitted) }()
	go func() { _, copyErr := io.Copy(os.Stdout, terminal); outputDone <- copyErr }()
	go func() { childDone <- child.Wait() }()
	select {
	case err := <-childDone:
		select {
		case <-outputDone:
		case <-time.After(250 * time.Millisecond):
		}
		return err
	case err := <-inputDone:
		_ = terminal.Close()
		_ = syscall.Kill(-child.Process.Pid, syscall.SIGHUP)
		select {
		case <-childDone:
		case <-time.After(500 * time.Millisecond):
			_ = syscall.Kill(-child.Process.Pid, syscall.SIGKILL)
			<-childDone
		}
		if errors.Is(err, io.EOF) {
			return nil
		}
		return err
	}
}

func main() {
	if err := run(os.Args[1:]); err != nil {
		var exit *exec.ExitError
		if errors.As(err, &exit) {
			os.Exit(exit.ExitCode())
		}
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

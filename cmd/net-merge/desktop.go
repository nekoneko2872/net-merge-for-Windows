package main

import (
	"context"
	"flag"
	"fmt"
	"net-merge/internal/desktop"
	"net-merge/internal/logx"
	"net-merge/internal/platform"
	"net-merge/internal/state"
	"os"
	"os/signal"
	"path/filepath"
	"syscall"
)

func cmdDesktop(args []string) {
	fs := flag.NewFlagSet("desktop-engine", flag.ExitOnError)
	dir := fs.String("state-dir", filepath.Join(state.DefaultDir(), "desktop"), "desktop settings and session directory")
	readOnly := fs.Bool("read-only", false, "inspect live adapters without changing routes")
	fs.Parse(args)
	if !*readOnly && !platform.IsAdmin() {
		die(fmt.Errorf("desktop-engine requires administrator rights; use NetMerge.Desktop.exe"))
	}
	if !*readOnly && !platform.SingleInstance() {
		die(fmt.Errorf("net-merge is already running; quit the existing tray before starting desktop mode"))
	}
	if err := os.MkdirAll(*dir, 0700); err != nil {
		die(err)
	}
	log, err := os.OpenFile(filepath.Join(*dir, "desktop-engine.log"), os.O_CREATE|os.O_TRUNC|os.O_WRONLY, 0600)
	if err != nil {
		die(err)
	}
	defer log.Close()
	logx.SetOutput(log)
	platform.RedirectStd(log)
	service, err := desktop.NewService(*dir, version, *readOnly)
	if err != nil {
		die(err)
	}
	defer service.Close()
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer cancel()
	if err = service.Serve(ctx); err != nil {
		die(err)
	}
}

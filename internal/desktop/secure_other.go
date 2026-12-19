//go:build !windows

package desktop

import "os"

func secureDir(path string) error { return os.Chmod(path, 0700) }

package desktop

import (
	"golang.org/x/sys/windows"
	"math"
	"runtime"
	"time"
	"unsafe"
)

var processMemory = windows.NewLazySystemDLL("psapi.dll").NewProc("GetProcessMemoryInfo")

type memoryCounters struct {
	Size, Faults                                                                                 uint32
	PeakWorkingSet, WorkingSet, PeakPaged, Paged, PeakNonPaged, NonPaged, Pagefile, PeakPagefile uintptr
}
type processSampler struct {
	at  time.Time
	cpu uint64
}

func (p *processSampler) sample() (uint64, float64) {
	var counters memoryCounters
	counters.Size = uint32(unsafe.Sizeof(counters))
	ok, _, _ := processMemory.Call(uintptr(windows.CurrentProcess()), uintptr(unsafe.Pointer(&counters)), uintptr(counters.Size))
	if ok == 0 {
		counters.WorkingSet = 0
	}
	var creation, exit, kernel, user windows.Filetime
	if windows.GetProcessTimes(windows.CurrentProcess(), &creation, &exit, &kernel, &user) != nil {
		return uint64(counters.WorkingSet), 0
	}
	total := (uint64(kernel.HighDateTime)<<32 | uint64(kernel.LowDateTime)) + (uint64(user.HighDateTime)<<32 | uint64(user.LowDateTime))
	now := time.Now()
	percent := 0.0
	if elapsed := now.Sub(p.at).Seconds(); !p.at.IsZero() && total >= p.cpu && elapsed > 0 {
		percent = math.Min(100, float64(total-p.cpu)*1e-7/elapsed/float64(runtime.NumCPU())*100)
	}
	p.at, p.cpu = now, total
	return uint64(counters.WorkingSet), percent
}

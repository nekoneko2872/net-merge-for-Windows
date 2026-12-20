package desktop

import (
	"encoding/binary"
	"golang.org/x/sys/windows"
	"net-merge/internal/engine"
	"net/netip"
	"unsafe"
)

var ipHelper = windows.NewLazySystemDLL("iphlpapi.dll")
var getTCP = ipHelper.NewProc("GetExtendedTcpTable")
var getUDP = ipHelper.NewProc("GetExtendedUdpTable")

func ownerTable(proc *windows.LazyProc, family, class uintptr) []byte {
	size := uint32(64 << 10)
	for range 4 {
		buf := make([]byte, size)
		code, _, _ := proc.Call(uintptr(unsafe.Pointer(&buf[0])), uintptr(unsafe.Pointer(&size)), 0, family, class, 0)
		if code == uintptr(windows.ERROR_INSUFFICIENT_BUFFER) {
			continue
		}
		if code != 0 || size > uint32(len(buf)) {
			return nil
		}
		return buf[:size]
	}
	return nil
}
func parseOwnerTable(out map[endpoint]uint32, data []byte, protocol string, v6 bool) {
	if len(data) < 4 {
		return
	}
	rowSize := 24
	if protocol == "udp" {
		rowSize = 12
	}
	if v6 {
		rowSize = 56
		if protocol == "udp" {
			rowSize = 28
		}
	}
	count := min(int(binary.LittleEndian.Uint32(data)), (len(data)-4)/rowSize)
	for i := 0; i < count; i++ {
		row := data[4+i*rowSize : 4+(i+1)*rowSize]
		var src, dst netip.AddrPort
		if v6 {
			src = netip.AddrPortFrom(netip.AddrFrom16([16]byte(row[:16])).Unmap(), binary.BigEndian.Uint16(row[20:22]))
			if protocol == "tcp" {
				dst = netip.AddrPortFrom(netip.AddrFrom16([16]byte(row[24:40])).Unmap(), binary.BigEndian.Uint16(row[44:46]))
			}
		} else {
			off := 0
			if protocol == "tcp" {
				off = 4
			}
			src = netip.AddrPortFrom(netip.AddrFrom4([4]byte(row[off:off+4])), binary.BigEndian.Uint16(row[off+4:off+6]))
			if protocol == "tcp" {
				dst = netip.AddrPortFrom(netip.AddrFrom4([4]byte(row[12:16])), binary.BigEndian.Uint16(row[16:18]))
			}
		}
		key := endpoint{protocol, src, dst}
		pid := binary.LittleEndian.Uint32(row[rowSize-4:])
		// Shared UDP ports are ambiguous. Never attribute them to an arbitrary application.
		if old, ok := out[key]; ok && old != pid {
			out[key] = 0
		} else {
			out[key] = pid
		}
	}
}
func readOwners() map[endpoint]uint32 {
	result := map[endpoint]uint32{}
	readProtocolTable(result, "tcp")
	readProtocolTable(result, "udp")
	return result
}

func readProtocolOwners(protocol string) map[endpoint]uint32 {
	result := map[endpoint]uint32{}
	readProtocolTable(result, protocol)
	return result
}
func readProtocolTable(result map[endpoint]uint32, protocol string) {
	proc, class := getTCP, uintptr(5)
	if protocol == "udp" {
		proc, class = getUDP, 1
	}
	parseOwnerTable(result, ownerTable(proc, windows.AF_INET, class), protocol, false)
	parseOwnerTable(result, ownerTable(proc, windows.AF_INET6, class), protocol, true)
}

func processPath(pid uint32) string {
	h, err := windows.OpenProcess(windows.PROCESS_QUERY_LIMITED_INFORMATION, false, pid)
	if err != nil {
		return ""
	}
	defer windows.CloseHandle(h)
	buf := make([]uint16, 32768)
	size := uint32(len(buf))
	if windows.QueryFullProcessImageName(h, 0, &buf[0], &size) != nil {
		return ""
	}
	return windows.UTF16ToString(buf[:size])
}

func readFlowOwners(flow engine.Flow) map[endpoint]uint32 {
	result := map[endpoint]uint32{}
	family := uintptr(windows.AF_INET)
	v6 := flow.Source.Addr().Is6()
	if v6 {
		family = windows.AF_INET6
	}
	proc, class := getTCP, uintptr(5)
	if flow.Protocol == "udp" {
		proc, class = getUDP, 1
	}
	parseOwnerTable(result, ownerTable(proc, family, class), flow.Protocol, v6)
	return result
}

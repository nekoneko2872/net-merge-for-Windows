//go:build !windows

package desktop

import "net-merge/internal/engine"

func readOwners() map[endpoint]uint32                     { return map[endpoint]uint32{} }
func processPath(pid uint32) string                       { return "" }
func readFlowOwners(flow engine.Flow) map[endpoint]uint32 { return map[endpoint]uint32{} }

func readProtocolOwners(protocol string) map[endpoint]uint32 { return map[endpoint]uint32{} }

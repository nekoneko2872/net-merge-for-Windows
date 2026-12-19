package main

import (
	"encoding/binary"
	"sync"
	"time"

	"golang.org/x/sys/unix"
)

type Counts struct {
	sync.Mutex
	active, udp [maxLinks + 1]int64
	valid       bool
}

func (c *Counts) apply(t Topology) bool {
	c.Lock()
	defer c.Unlock()
	for _, l := range t.Links {
		l.Connections = c.active[l.ID]
		l.UDP = c.udp[l.ID]
		if !c.valid {
			l.Connections = 0
			l.UDP = 0
		}
	}
	return c.valid
}
func attr(data []byte, k uint16) []byte {
	for len(data) >= 4 {
		n := int(binary.NativeEndian.Uint16(data))
		if n < 4 || n > len(data) {
			break
		}
		if binary.NativeEndian.Uint16(data[2:])&0x3fff == k {
			return data[4:n]
		}
		n = (n + 3) &^ 3
		if n > len(data) {
			break
		}
		data = data[n:]
	}
	return nil
}

// CTA_MARK; CTA_TUPLE_ORIG / CTA_TUPLE_PROTO / CTA_PROTO_NUM.
func flow(data []byte) (int, bool) {
	mark := attr(data, 8)
	if len(mark) != 4 {
		return 0, false
	}
	id := binary.BigEndian.Uint32(mark) - tag
	if id == 0 || id > maxLinks {
		return 0, false
	}
	proto := attr(attr(attr(data, 1), 2), 1)
	return int(id), len(proto) > 0 && proto[0] == unix.IPPROTO_UDP
}

func (c *Counts) watch() {
	for delay := time.Second; ; delay = min(time.Minute, delay*2) {
		c.receive()
		c.Lock()
		c.valid = false
		c.Unlock()
		time.Sleep(delay)
	}
}
func (c *Counts) receive() {
	fd, e := unix.Socket(unix.AF_NETLINK, unix.SOCK_RAW|unix.SOCK_CLOEXEC, unix.NETLINK_NETFILTER)
	if e != nil {
		return
	}
	defer unix.Close(fd)
	unix.SetsockoptInt(fd, unix.SOL_SOCKET, unix.SO_RCVBUF, 256<<10)
	if unix.Bind(fd, &unix.SockaddrNetlink{Family: unix.AF_NETLINK, Groups: 1 | 4}) != nil {
		return
	}
	// Ask for a streaming dump once per subscription, never in a scheduler tick.
	var req [20]byte
	order := binary.NativeEndian
	order.PutUint32(req[:], 20)
	order.PutUint16(req[4:], 0x101)
	order.PutUint16(req[6:], unix.NLM_F_REQUEST|unix.NLM_F_DUMP)
	order.PutUint32(req[8:], 1)
	if unix.Sendto(fd, req[:], 0, &unix.SockaddrNetlink{Family: unix.AF_NETLINK}) != nil {
		return
	}
	c.Lock()
	clear(c.active[:])
	clear(c.udp[:])
	c.Unlock()
	buf := make([]byte, 65536)
	for {
		n, _, flags, sa, e := unix.Recvmsg(fd, buf, nil, 0)
		if e == unix.EINTR {
			continue
		}
		if e != nil || n < 16 || flags&unix.MSG_TRUNC != 0 {
			return
		}
		if sa.(*unix.SockaddrNetlink).Pid != 0 {
			continue
		}
		for data := buf[:n]; len(data) >= 16; {
			size := int(order.Uint32(data))
			if size < 16 || size > len(data) {
				return
			}
			typ := order.Uint16(data[4:])
			if order.Uint16(data[6:])&unix.NLM_F_DUMP_INTR != 0 {
				return
			}
			switch typ {
			case unix.NLMSG_ERROR, unix.NLMSG_OVERRUN:
				return
			case unix.NLMSG_DONE:
				c.Lock()
				c.valid = true
				c.Unlock()
			case 0x100, 0x102:
				if size >= 20 {
					id, udp := flow(data[20:size])
					if id != 0 {
						delta := int64(1)
						if typ == 0x102 {
							delta = -1
						}
						c.Lock()
						c.active[id] = max(0, c.active[id]+delta)
						if udp {
							c.udp[id] = max(0, c.udp[id]+delta)
						}
						c.Unlock()
					}
				}
			}
			size = (size + 3) &^ 3
			if size > len(data) {
				break
			}
			data = data[size:]
		}
	}
}

//go:build !windows

package desktop

type processSampler struct{}

func (p *processSampler) sample() (uint64, float64) { return 0, 0 }

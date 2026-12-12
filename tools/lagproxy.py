# Fake network lag for testing: a UDP relay on 127.0.0.1:7778 that forwards to a host on 7777,
# delaying each packet by delay_ms ± jitter_ms and dropping a fraction of them.
# Usage: python3 tools/lagproxy.py <delay_ms> <jitter_ms> [loss 0..1] [outage_at_s outage_len_s], then join 127.0.0.1:7778.
# With an outage, every packet both ways is dropped for outage_len_s seconds, starting outage_at_s
# seconds after the first packet: a Wi-Fi drop, or a client whose game froze.
import socket, sys, time, random, heapq, select
delay=float(sys.argv[1])/1000; jitter=float(sys.argv[2])/1000; loss=float(sys.argv[3]) if len(sys.argv)>3 else 0
outage_at=float(sys.argv[4]) if len(sys.argv)>4 else -1; outage_len=float(sys.argv[5]) if len(sys.argv)>5 else 0
lis=socket.socket(socket.AF_INET,socket.SOCK_DGRAM); lis.bind(('127.0.0.1',7778))
up=socket.socket(socket.AF_INET,socket.SOCK_DGRAM); up.bind(('127.0.0.1',0))
client=None; q=[]; n=0; first=None; said=0
while True:
    now=time.time()
    t=max(0,(q[0][0]-now)) if q else 0.01
    r,_,_=select.select([lis,up],[],[],min(t,0.01))
    now=time.time()
    for s in r:
        data,addr=s.recvfrom(65536)
        if first is None: first=now
        if outage_at>=0 and outage_at<=now-first<outage_at+outage_len:
            if said==0: print(f"lagproxy: outage for {outage_len:g} s", flush=True); said=1
            continue
        if said==1: print("lagproxy: outage over", flush=True); said=2
        if random.random()<loss: continue
        d=now+delay+random.uniform(-jitter,jitter); n+=1
        if s is lis:
            client=addr; heapq.heappush(q,(d,n,up,data,('127.0.0.1',7777)))
        elif client: heapq.heappush(q,(d,n,lis,data,client))
    while q and q[0][0]<=time.time():
        _,_,s,data,addr=heapq.heappop(q); s.sendto(data,addr)

from time import time

def started_time():
	return int(1000 * time())
def elapsed_time(start):
	return int(1000 * time()) - start
def Sum(a):
    sum = 0
    l = len(a)
    i = 0
    while i < l:
        sum += a[i]
        i += 1
    return sum

N = 1000

_40k = list(range(0, 40 * 1000))

print("Python... About to sum 0...40k x 1,000 times...")
print("(Press return)")
input()

t0 = started_time()
s = 0
for i in range(0, N):
    s += Sum(_40k)
elapsed = elapsed_time(t0)
print("Sum(40k) x 1000 times = " + str(s) + " in " + str(elapsed) + " ms")
print("(Press return to exit)")
input()
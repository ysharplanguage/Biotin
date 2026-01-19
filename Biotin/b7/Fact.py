from time import time

def started_time():
	return int(1000 * time())
def elapsed_time(start):
	return int(1000 * time()) - start
def Fact(n):
    if 0 < n:
        return n * Fact(n - 1)
    return 1

N = 10 * 1000 * 1000

print("Python... About to compute 12! x 10,000,000 times...")
print("(Press return)")
input()

t0 = started_time()
for i in range(0, N):
	fact12 = Fact(12)
elapsed = elapsed_time(t0)
print("12! = " + str(fact12) + " x 10,000,000 times in " + str(elapsed) + " ms")
print("(Press return to exit)")
input()
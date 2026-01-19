from time import time

def started_time():
	return int(1000 * time())
def elapsed_time(start):
	return int(1000 * time()) - start
def Fib(n):
    if n <= 1:
        return n
    return Fib(n - 1) + Fib(n - 2)

print("Python... About to compute Fib(40) (only once)...")
print("(Press return)")
input()

t0 = started_time()
fib40 = Fib(40)
elapsed = elapsed_time(t0)
print("Fib(40) = " + str(fib40) + " in " + str(elapsed) + " ms")

print("(Press return to exit)")
input()
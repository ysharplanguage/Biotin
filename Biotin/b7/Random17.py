import random
from time import time

def started_time():
	return int(1000 * time())
def elapsed_time(start):
	return int(1000 * time()) - start
def modulo_17(s):
    n = int(s)
    return n % 17 == 0

some_big_N = 10 * 1000 * 1000
random_numbers = [str(random.randint(0, 2147483647)) for _ in range(some_big_N)]
print(f"Python... About to parse and filter (modulo 17) {len(random_numbers):,} random integers...")
print(f"First: {random_numbers[0]}")
print(f"Last : {random_numbers[len(random_numbers) - 1]}")
print("(Press return)")
input()
t0 = started_time()
random_numbers_modulo_17 = list(filter(modulo_17, random_numbers))
elapsed = elapsed_time(t0)
print(f"Filtered in {elapsed} ms")
print(f"(first: {random_numbers_modulo_17[0]}/17={int(random_numbers_modulo_17[0])//17}, last: {random_numbers_modulo_17[len(random_numbers_modulo_17) - 1]}/17={int(random_numbers_modulo_17[len(random_numbers_modulo_17) - 1])//17} ... out of {len(random_numbers_modulo_17)})")
print("(Press return to exit)")
input()
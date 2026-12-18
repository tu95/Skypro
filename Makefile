CC            := /usr/bin/clang
ARCH          := -arch arm64 -mmacosx-version-min=13.0
TEST_BIN      := test_hid_protocols
TESTER_BIN    := test_classifier

.PHONY: all build test e2e clean

all: build

build:
	./build.sh

test: build
	bash tests/test_bundle_driver.sh
	$(CC) $(ARCH) -O2 -Wall -Wextra -Isrc/common -framework CoreGraphics \
		-o $(TEST_BIN) tests/test_hid_protocols.c
	./$(TEST_BIN) ./SkyproHIDBridge
	swiftc -O -swift-version 5 -warnings-as-errors \
		-target arm64-apple-macos13.0 \
		-module-cache-path .build/modcache \
		-framework Cocoa -framework CoreGraphics \
		tester/src/ProcessResolver.swift \
		tester/src/EventModels.swift \
		tester/src/EventLogWriter.swift \
		tester/tests/test_classifier.swift \
		-o $(TESTER_BIN)
	./$(TESTER_BIN)

e2e:
	python3 tests/run_e2e_suite.py

clean:
	rm -rf .build Skypro.app SkyproTester.app SkyPro.app SkyDriver.app SkyproHIDBridge SkyProHIDBridge SkyDriverHIDBridge $(TEST_BIN) $(TESTER_BIN)

package fsd

// 通过 go test -overlay 加载到只读的 can-fsd 仓库，复用真实协议服务及其内存账号。
import (
	"context"
	"net"
	"os"
	"os/exec"
	"testing"
	"time"

	"github.com/JianyueLab-Org/can-fsd/internal/store"
)

func TestCanRadarClientTransfer(t *testing.T) {
	h := newHarness(t, harnessOptions{users: map[string]*store.User{
		"1000": {Username: "1000", Password: testSecretHash, Rating: store.RatingObserver},
		"1001": {Username: "1001", Password: testSecretHash, Rating: 5},
		"1002": {Username: "1002", Password: testSecretHash, Rating: 5},
	}})
	other := h.loginATC(t, "OTHER_TWR", "1002", 5)
	positionATC(other)
	h.loginPilot(t, "CCA101", "1000", 100)
	_, port, err := net.SplitHostPort(h.addr)
	if err != nil { t.Fatal(err) }
	ctx, stop := context.WithTimeout(context.Background(), 25*time.Second)
	defer stop()
	cmd := exec.CommandContext(ctx, "dotnet", os.Getenv("CAN_FSD_TEST_DLL"), "--can-harness", port)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	if err := cmd.Start(); err != nil { t.Fatal(err) }
	other.expectWithin("$CQTEST_TWR:@94835:TA:CCA101:35000", 10*time.Second)
	other.expect("$CQTEST_TWR:@94835:SC:CCA101:H270")
	other.send("$CQOTHER_TWR:@94835:SC:CCA101:ABC")
	other.expectWithin("$HOTEST_TWR:OTHER_TWR:CCA101", 10*time.Second)
	if h.server.TrackOwners()["CCA101"] != "TEST_TWR" { t.Fatal("origin does not own aircraft") }
	other.send("$HAOTHER_TWR:TEST_TWR:CCA101")
	other.send("$CQOTHER_TWR:@94835:HT:CCA101:TEST_TWR")
	other.send("$HOOTHER_TWR:TEST_TWR:CCA101")
	other.expect("$HATEST_TWR:OTHER_TWR:CCA101")
	other.expect("$CQTEST_TWR:@94835:HT:CCA101:OTHER_TWR")
	other.expect("$CQTEST_TWR:@94835:DR:CCA101")
	if err := cmd.Wait(); err != nil { t.Fatal(err) }
	if h.server.TrackOwners()["CCA101"] != "" { t.Fatal("released aircraft still owned") }
}
